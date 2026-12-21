//go:build darwin

package main

import (
	"context"
	"encoding/json"
	"fmt"
	"math"
	"os"
	"os/exec"
	"regexp"
	"runtime"
	"strconv"
	"strings"
	"time"
)

func runCmd(timeout time.Duration, name string, args ...string) string {
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	cmd := exec.CommandContext(ctx, name, args...)
	out, err := cmd.CombinedOutput()
	if err != nil && len(out) == 0 {
		return ""
	}
	return strings.TrimSpace(string(out))
}

func sysctlStr(key string) string {
	return runCmd(2*time.Second, "sysctl", "-n", key)
}

func sysctlInt64(key string) int64 {
	s := sysctlStr(key)
	v, _ := strconv.ParseInt(strings.TrimSpace(s), 10, 64)
	return v
}

func CollectHardwareReport(version string) *HardwareReport {
	r := &HardwareReport{
		Version:     version,
		CollectedAt: time.Now().Format("02/01/2006 15:04:05"),
		Platform:    "macOS",
		Arch:        runtime.GOARCH,
		IsMock:      false,
	}

	r.System.Hostname, _ = os.Hostname()
	r.System.OSVersion = sysctlStr("kern.osproductversion")
	r.System.OSBuild = sysctlStr("kern.osversion")
	r.System.ModelIdentifier = sysctlStr("hw.model")
	upSec := getUptimeSeconds()
	r.System.UptimeSeconds = upSec
	r.System.UptimeText = formatUptime(upSec)

	r.CPU.Brand = sysctlStr("machdep.cpu.brand_string")
	r.CPU.PhysicalCore = int(sysctlInt64("hw.physicalcpu"))
	r.CPU.LogicalCore = int(sysctlInt64("hw.logicalcpu"))
	if runtime.GOARCH == "arm64" {
		r.CPU.Architecture = "Apple Silicon (ARM64)"
	} else {
		r.CPU.Architecture = "Intel x86_64"
	}

	memBytes := uint64(sysctlInt64("hw.memsize"))
	r.Memory.TotalBytes = memBytes
	r.Memory.TotalGB = float64(memBytes) / (1024 * 1024 * 1024)

	spRaw := runCmd(10*time.Second, "system_profiler", "-json",
		"SPHardwareDataType",
		"SPDisplaysDataType",
		"SPMemoryDataType",
		"SPStorageDataType",
		"SPPowerDataType",
	)
	if spRaw != "" {
		var sp map[string]json.RawMessage
		if err := json.Unmarshal([]byte(spRaw), &sp); err == nil {
			parseHardwareSP(sp["SPHardwareDataType"], r)
			parseDisplaysSP(sp["SPDisplaysDataType"], r)
			parseMemorySP(sp["SPMemoryDataType"], r)
			parseStorageSP(sp["SPStorageDataType"], r)
			parsePowerSP(sp["SPPowerDataType"], r)
		}
	}

	enrichBatteryFromIOReg(&r.Battery)
	collectScreenCheck(r)
	collectSecurity(r)

	if r.System.ModelName == "" {
		r.System.ModelName = r.System.ModelIdentifier
	}
	if r.CPU.Chip == "" {
		r.CPU.Chip = r.CPU.Brand
	}
	if r.Memory.Type == "" {
		if runtime.GOARCH == "arm64" {
			r.Memory.Type = "Unified Memory"
		} else {
			r.Memory.Type = "DDR"
		}
	}

	r.PlainText = buildPlainTextReport(r)
	return r
}

func asMapSlice(raw json.RawMessage) []map[string]any {
	if len(raw) == 0 {
		return nil
	}
	var list []map[string]any
	_ = json.Unmarshal(raw, &list)
	return list
}

func strVal(m map[string]any, keys ...string) string {
	for _, k := range keys {
		if v, ok := m[k]; ok && v != nil {
			switch t := v.(type) {
			case string:
				if strings.TrimSpace(t) != "" {
					return strings.TrimSpace(t)
				}
			case float64:
				return strconv.FormatFloat(t, 'f', -1, 64)
			case bool:
				if t {
					return "Yes"
				}
				return "No"
			}
		}
	}
	return ""
}

func numVal(m map[string]any, keys ...string) float64 {
	for _, k := range keys {
		if v, ok := m[k]; ok && v != nil {
			switch t := v.(type) {
			case float64:
				return t
			case string:
				if f, err := strconv.ParseFloat(strings.TrimSpace(t), 64); err == nil {
					return f
				}
			}
		}
	}
	return 0
}

func parseHardwareSP(raw json.RawMessage, r *HardwareReport) {
	items := asMapSlice(raw)
	if len(items) == 0 {
		return
	}
	h := items[0]
	r.System.ModelName = strVal(h, "machine_name")
	if id := strVal(h, "machine_model"); id != "" {
		r.System.ModelIdentifier = id
	}
	r.System.ModelNumber = strVal(h, "model_number")
	r.System.SerialNumber = strVal(h, "serial_number")
	if chip := strVal(h, "chip_type", "cpu_type"); chip != "" {
		r.CPU.Chip = chip
	}
	if cores := strVal(h, "number_processors"); cores != "" {
		r.CPU.CoreDetail = cores
	}
	act := strings.ToLower(strVal(h, "activation_lock_status"))
	switch {
	case strings.Contains(act, "disabled"):
		r.System.ActivationLock = "Tắt (An toàn)"
		r.Security.ActivationLock = "disabled"
	case strings.Contains(act, "enabled"):
		r.System.ActivationLock = "Đang bật (Có iCloud!)"
		r.Security.ActivationLock = "enabled"
	default:
		r.System.ActivationLock = "Không xác định"
		r.Security.ActivationLock = "unknown"
	}
}

func parseDisplaysSP(raw json.RawMessage, r *HardwareReport) {
	for _, g := range asMapSlice(raw) {
		gpu := GPUInfo{
			Name:   strVal(g, "sppci_model", "_name"),
			Vendor: strVal(g, "spdisplays_vendor"),
			Cores:  strVal(g, "sppci_cores"),
			VRAM:   strVal(g, "spdisplays_vram", "spdisplays_vram_shared"),
			Metal:  strVal(g, "spdisplays_mtlgpufamilysupport", "spdisplays_metal"),
		}
		if gpu.Name != "" {
			r.GPUs = append(r.GPUs, gpu)
		}
		if ndrvs, ok := g["spdisplays_ndrvs"].([]any); ok {
			for _, dAny := range ndrvs {
				dm, ok := dAny.(map[string]any)
				if !ok {
					continue
				}
				dispType := strVal(dm, "spdisplays_display_type")
				connType := strVal(dm, "spdisplays_connection_type")
				builtIn := strings.Contains(strings.ToLower(connType), "internal") ||
					strings.Contains(strings.ToLower(dispType), "built-in") ||
					strings.Contains(strings.ToLower(dispType), "lcd")
				retina := strings.Contains(strings.ToLower(dispType), "retina") ||
					strings.Contains(strings.ToLower(strVal(dm, "spdisplays_pixelresolution")), "retina")
				d := DisplayInfo{
					Name:       strVal(dm, "_name"),
					Resolution: strVal(dm, "_spdisplays_pixels", "spdisplays_pixelresolution"),
					UIRes:      strVal(dm, "_spdisplays_resolution", "spdisplays_resolution"),
					Type:       dispType,
					BuiltIn:    builtIn,
					Retina:     retina,
				}
				if d.Name == "" {
					d.Name = "Built-in Display"
				}
				r.Displays = append(r.Displays, d)
			}
		}
	}
}

func parseMemorySP(raw json.RawMessage, r *HardwareReport) {
	for _, m := range asMapSlice(raw) {
		if t := strVal(m, "dimm_type"); t != "" && r.Memory.Type == "" {
			r.Memory.Type = t
		}
		if man := strVal(m, "dimm_manufacturer"); man != "" && r.Memory.Manufacturer == "" {
			r.Memory.Manufacturer = man
		}
	}
}

func parseStorageSP(raw json.RawMessage, r *HardwareReport) {
	seen := map[string]bool{}
	for _, s := range asMapSlice(raw) {
		mount := strVal(s, "mount_point")
		volName := strVal(s, "_name")
		sizeBytes := numVal(s, "size_in_bytes")
		freeBytes := numVal(s, "free_space_in_bytes")
		if sizeBytes <= 0 {
			continue
		}
		if mount == "" || (strings.HasPrefix(mount, "/System/Volumes/") && mount != "/System/Volumes/Data") {
			continue
		}
		key := fmt.Sprintf("%s|%.0f", mount, sizeBytes)
		if seen[key] {
			continue
		}
		seen[key] = true

		st := StorageInfo{
			Name:       volName,
			VolumeName: volName,
			MountPoint: mount,
			TotalGB:    sizeBytes / 1e9,
			FreeGB:     freeBytes / 1e9,
			FileSystem: strVal(s, "file_system"),
		}
		if st.TotalGB > 0 {
			st.UsedGB = math.Max(0, st.TotalGB-st.FreeGB)
			st.UsedPercent = (st.UsedGB / st.TotalGB) * 100
		}
		if pd, ok := s["physical_drive"].(map[string]any); ok {
			st.DeviceModel = strVal(pd, "device_name")
			st.Protocol = strVal(pd, "protocol")
			st.MediumType = strVal(pd, "medium_type")
			st.SmartStatus = strVal(pd, "smart_status")
			if st.DeviceModel != "" {
				st.Name = st.DeviceModel
			}
		}
		if st.SmartStatus == "" {
			st.SmartStatus = "Verified"
		}
		r.Storage = append(r.Storage, st)
	}
}

func parsePowerSP(raw json.RawMessage, r *HardwareReport) {
	for _, p := range asMapSlice(raw) {
		name := strVal(p, "_name")
		if name == "spbattery_information" {
			r.Battery.Present = true
			if health, ok := p["sppower_battery_health_info"].(map[string]any); ok {
				if c := int(numVal(health, "sppower_battery_cycle_count")); c > 0 {
					r.Battery.CycleCount = c
				}
				if cond := strVal(health, "sppower_battery_health"); cond != "" {
					r.Battery.Condition = cond
				}
				if maxPct := strVal(health, "sppower_battery_health_maximum_capacity"); maxPct != "" {
					clean := strings.TrimSuffix(maxPct, "%")
					if f, err := strconv.ParseFloat(strings.TrimSpace(clean), 64); err == nil && f > 0 {
						r.Battery.HealthPercent = f
					}
				}
			}
			if chg, ok := p["sppower_battery_charge_info"].(map[string]any); ok {
				if pct := int(numVal(chg, "sppower_battery_state_of_charge")); pct > 0 {
					r.Battery.Percent = pct
				}
				if strings.EqualFold(strVal(chg, "sppower_battery_is_charging"), "TRUE") {
					r.Battery.IsCharging = true
				}
			}
		}
		if name == "sppower_ac_charger_information" {
			if w := int(numVal(p, "sppower_ac_charger_watts")); w > 0 {
				r.Battery.AdapterWatts = w
			}
			if an := strVal(p, "sppower_ac_charger_name"); an != "" {
				r.Battery.AdapterName = an
			}
			if strings.EqualFold(strVal(p, "sppower_battery_charger_connected"), "TRUE") {
				r.Battery.ExternalPower = true
			}
		}
	}
}

var (
	reIORegInt  = regexp.MustCompile(`"([A-Za-z0-9_]+)"\s*=\s*(-?\d+)`)
	reIORegBool = regexp.MustCompile(`"([A-Za-z0-9_]+)"\s*=\s*(Yes|No)`)
)

func enrichBatteryFromIOReg(b *BatteryInfo) {
	out := runCmd(3*time.Second, "ioreg", "-rw0", "-c", "AppleSmartBattery")
	if out == "" {
		return
	}
	b.Present = true

	ints := map[string]int{}
	for _, m := range reIORegInt.FindAllStringSubmatch(out, -1) {
		if v, err := strconv.Atoi(m[2]); err == nil {
			ints[m[1]] = v
		}
	}
	bools := map[string]bool{}
	for _, m := range reIORegBool.FindAllStringSubmatch(out, -1) {
		bools[m[1]] = m[2] == "Yes"
	}

	if v, ok := ints["CycleCount"]; ok {
		b.CycleCount = v
	}
	if v, ok := ints["DesignCycleCount9C"]; ok {
		b.DesignCycle = v
	}
	if b.DesignCycle == 0 {
		b.DesignCycle = 1000
	}
	if v, ok := ints["DesignCapacity"]; ok && v > 0 {
		b.DesignCapacity = v
	}
	if rawMax, ok := ints["AppleRawMaxCapacity"]; ok && rawMax > 100 {
		b.MaxCapacity = rawMax
	} else if maxC, ok := ints["MaxCapacity"]; ok && maxC > 100 {
		b.MaxCapacity = maxC
	}
	if rawCur, ok := ints["AppleRawCurrentCapacity"]; ok && rawCur >= 0 {
		b.CurrentCapacity = rawCur
	} else if cur, ok := ints["CurrentCapacity"]; ok {
		b.CurrentCapacity = cur
	}
	if pct, ok := ints["CurrentCapacity"]; ok && pct >= 0 && pct <= 100 {
		b.Percent = pct
	} else if b.MaxCapacity > 0 && b.CurrentCapacity > 0 {
		p := int(math.Round(float64(b.CurrentCapacity) / float64(b.MaxCapacity) * 100))
		if p > 100 {
			p = 100
		}
		b.Percent = p
	}
	if b.HealthPercent <= 0 && b.DesignCapacity > 0 && b.MaxCapacity > 0 {
		h := float64(b.MaxCapacity) / float64(b.DesignCapacity) * 100
		if h > 105 {
			h = 100
		}
		b.HealthPercent = math.Round(h*10) / 10
	}
	if temp, ok := ints["Temperature"]; ok && temp > 0 {
		tC := float64(temp) / 100.0
		if tC > 200 {
			tC -= 273.15
		}
		b.TemperatureC = math.Round(tC*10) / 10
	}
	if v, ok := ints["Voltage"]; ok {
		b.VoltageMV = v
	}
	if a, ok := ints["InstantAmperage"]; ok {
		b.AmperageMA = a
	} else if a, ok := ints["Amperage"]; ok {
		b.AmperageMA = a
	}
	if b.VoltageMV > 0 && b.AmperageMA != 0 {
		w := (float64(b.VoltageMV) * float64(b.AmperageMA)) / 1_000_000.0
		b.PowerWatts = math.Round(math.Abs(w)*10) / 10
	}
	if v, ok := bools["IsCharging"]; ok {
		b.IsCharging = v
	}
	if v, ok := bools["ExternalConnected"]; ok {
		b.ExternalPower = v
	}
	if b.Condition == "" {
		if b.HealthPercent >= 80 || b.HealthPercent == 0 {
			b.Condition = "Normal"
		} else {
			b.Condition = "Service Recommended"
		}
	}
	switch {
	case b.IsCharging:
		b.StateText = "Đang sạc"
	case b.ExternalPower:
		b.StateText = "Cắm sạc"
	default:
		b.StateText = "Đang dùng pin"
	}
}

func collectScreenCheck(r *HardwareReport) {
	sc := ScreenCheck{
		Status:        "info",
		TrueToneState: "Chưa xác định",
	}

	var builtIn *DisplayInfo
	for i := range r.Displays {
		if r.Displays[i].BuiltIn {
			builtIn = &r.Displays[i]
			break
		}
	}
	if builtIn == nil && len(r.Displays) > 0 {
		builtIn = &r.Displays[0]
	}
	if builtIn != nil {
		sc.BuiltInName = builtIn.Name
		sc.Resolution = builtIn.Resolution
		sc.Retina = builtIn.Retina
	}

	// Check CoreBrightness plist for True Tone (CBColorAdaptationEnabled)
	cb := runCmd(2*time.Second, "defaults", "read", "/Library/Preferences/com.apple.CoreBrightness")
	cbLow := strings.ToLower(cb)
	hasTrueToneKey := strings.Contains(cbLow, "cbcoloradaptationenabled")
	trueToneOn := strings.Contains(cbLow, "cbcoloradaptationenabled = 1")

	// Check Ambient Light Sensor in IORegistry (lost when non-genuine screen is swapped without programmer)
	alsOut := runCmd(2*time.Second, "sh", "-c", "ioreg -l | grep -i -m 1 -E 'AmbientLightSensor|AppleLMUController|ALS'")
	sc.AmbientSensor = strings.TrimSpace(alsOut) != ""

	if builtIn != nil && !builtIn.BuiltIn {
		sc.Status = "info"
		sc.Verdict = "Màn hình ngoài"
		sc.TrueToneState = "Tùy màn hình"
		sc.Note = "Máy đang xuất hình ra màn hình rời."
		r.ScreenCheck = sc
		return
	}

	if hasTrueToneKey && sc.AmbientSensor {
		sc.Status = "good"
		if trueToneOn {
			sc.TrueToneState = "Có hỗ trợ (Đang bật)"
		} else {
			sc.TrueToneState = "Có hỗ trợ (Đang tắt)"
		}
		sc.Verdict = "Màn hình Zin (Có True Tone & Cảm biến ánh sáng)"
		sc.Note = "True Tone và cảm biến ánh sáng hoạt động bình thường — dấu hiệu màn hình gốc theo máy."
	} else if hasTrueToneKey || sc.AmbientSensor {
		sc.Status = "good"
		if trueToneOn {
			sc.TrueToneState = "Đang bật"
		} else if hasTrueToneKey {
			sc.TrueToneState = "Có hỗ trợ"
		} else {
			sc.TrueToneState = "Cần kiểm tra trong Cài đặt > Màn hình"
		}
		sc.Verdict = "Bình thường (Có cảm biến / True Tone)"
		sc.Note = "Vào Cài đặt > Màn hình để gạt thử công tắc True Tone xác nhận thêm."
	} else {
		sc.Status = "warn"
		sc.TrueToneState = "Không phát hiện True Tone"
		sc.Verdict = "Cảnh báo: Không thấy True Tone (Kiểm tra màn thay / đời cũ)"
		sc.Note = "MacBook từ 2018 trở lên nếu mất mục True Tone trong Cài đặt > Màn hình thường do đã thay màn hình không chép mã."
	}

	r.ScreenCheck = sc
}

var reAppleID = regexp.MustCompile(`AccountID\s*=\s*"?([^";\n]+)"?`)

func collectSecurity(r *HardwareReport) {
	// 1. Check /etc/hosts for MDM bypass entries
	if hostsRaw, err := os.ReadFile("/etc/hosts"); err == nil {
		mdmHosts := []string{
			"albert.apple.com",
			"iprofiles.apple.com",
			"mdmenrollment.apple.com",
			"deviceenrollment.apple.com",
			"gdmf.apple.com",
		}
		for _, line := range strings.Split(string(hostsRaw), "\n") {
			trimmed := strings.TrimSpace(line)
			if trimmed == "" || strings.HasPrefix(trimmed, "#") {
				continue
			}
			low := strings.ToLower(trimmed)
			for _, h := range mdmHosts {
				if strings.Contains(low, h) {
					r.Security.HostsBlocked = append(r.Security.HostsBlocked, h)
				}
			}
		}
	}

	// 2. Check .cloudConfigHasActivationRecord (hidden MDM/DEP trace)
	if _, err := os.Stat("/var/db/ConfigurationProfiles/Settings/.cloudConfigHasActivationRecord"); err == nil {
		r.Security.CloudRecord = true
	}

	// 3. MDM / DEP status via profiles
	prof := runCmd(3*time.Second, "profiles", "status", "-type", "enrollment")
	low := strings.ToLower(prof)
	switch {
	case len(r.Security.HostsBlocked) > 0:
		r.Security.MDMStatus = "bypass"
		r.Security.MDMDetail = "Phát hiện chặn domain Apple trong /etc/hosts: " + strings.Join(r.Security.HostsBlocked, ", ")
	case strings.Contains(low, "enrolled via dep: yes") || strings.Contains(low, "mdm enrollment: yes"):
		r.Security.MDMStatus = "enrolled"
		r.Security.DEPEnrolled = strings.Contains(low, "enrolled via dep: yes")
		r.Security.MDMEnrolled = strings.Contains(low, "mdm enrollment: yes")
		r.Security.MDMDetail = strings.ReplaceAll(prof, "\n", " | ")
	case r.Security.CloudRecord:
		r.Security.MDMStatus = "bypass"
		r.Security.MDMDetail = "Có file .cloudConfigHasActivationRecord (dấu vết máy từng dính DEP/MDM)"
	case strings.Contains(low, "enrolled via dep: no") && strings.Contains(low, "mdm enrollment: no"):
		r.Security.MDMStatus = "clean"
		r.Security.MDMDetail = "Không DEP · Không MDM · File hosts sạch"
	default:
		r.Security.MDMStatus = "unknown"
		if prof != "" {
			r.Security.MDMDetail = strings.ReplaceAll(prof, "\n", " | ")
		} else {
			r.Security.MDMDetail = "Không đọc được trạng thái profiles"
		}
	}

	// 4. iCloud signed-in accounts on this Mac
	mm := runCmd(2*time.Second, "defaults", "read", "MobileMeAccounts", "Accounts")
	if mm != "" {
		seenID := map[string]bool{}
		for _, m := range reAppleID.FindAllStringSubmatch(mm, -1) {
			id := strings.TrimSpace(m[1])
			if id != "" && !seenID[id] {
				seenID[id] = true
				r.Security.ICloudAccounts = append(r.Security.ICloudAccounts, id)
			}
		}
	}
	if len(r.Security.ICloudAccounts) > 0 {
		r.Security.ICloudStatus = "signed_in"
	} else {
		r.Security.ICloudStatus = "clean"
	}

	// 5. Find My Mac token in NVRAM (detects hidden iCloud / Find My)
	nv := runCmd(2*time.Second, "nvram", "-p")
	if strings.Contains(strings.ToLower(nv), "fmm-mobileme-token") {
		r.Security.FindMyStatus = "on"
	} else if nv != "" {
		r.Security.FindMyStatus = "off"
	} else {
		r.Security.FindMyStatus = "unknown"
	}

	// 6. FileVault & SIP
	fv := runCmd(2*time.Second, "fdesetup", "status")
	if strings.Contains(strings.ToLower(fv), "is on") {
		r.Security.FileVault = "Bật"
	} else if strings.Contains(strings.ToLower(fv), "is off") {
		r.Security.FileVault = "Tắt"
	} else {
		r.Security.FileVault = fv
	}

	sip := runCmd(2*time.Second, "csrutil", "status")
	if strings.Contains(strings.ToLower(sip), "enabled") {
		r.Security.SIP = "Bật"
	} else if strings.Contains(strings.ToLower(sip), "disabled") {
		r.Security.SIP = "Tắt"
	} else {
		r.Security.SIP = sip
	}
}

var reBootSec = regexp.MustCompile(`sec\s*=\s*(\d+)`)

func getUptimeSeconds() int64 {
	s := sysctlStr("kern.boottime")
	m := reBootSec.FindStringSubmatch(s)
	if len(m) >= 2 {
		if bootSec, err := strconv.ParseInt(m[1], 10, 64); err == nil {
			diff := time.Now().Unix() - bootSec
			if diff > 0 {
				return diff
			}
		}
	}
	return 0
}

var (
	reTopCPU   = regexp.MustCompile(`CPU usage:\s*([\d.]+)%\s*user,\s*([\d.]+)%\s*sys,\s*([\d.]+)%\s*idle`)
	rePageSize = regexp.MustCompile(`page size of (\d+) bytes`)
	reVMStat   = regexp.MustCompile(`^([^:]+):\s+(\d+)\.`)
)

func CollectLiveTelemetry() *LiveTelemetry {
	t := &LiveTelemetry{Timestamp: time.Now().UnixMilli()}

	topOut := runCmd(2*time.Second, "top", "-l", "1", "-n", "0", "-s", "0")
	if m := reTopCPU.FindStringSubmatch(topOut); len(m) == 4 {
		idle, _ := strconv.ParseFloat(m[3], 64)
		t.CPUPercent = math.Round((100.0-idle)*10) / 10
		if t.CPUPercent < 0 {
			t.CPUPercent = 0
		}
	}

	totalBytes := float64(sysctlInt64("hw.memsize"))
	t.MemTotalGB = math.Round((totalBytes/(1024*1024*1024))*10) / 10
	vmOut := runCmd(2*time.Second, "vm_stat")
	pageSize := float64(4096)
	if m := rePageSize.FindStringSubmatch(vmOut); len(m) == 2 {
		if ps, err := strconv.ParseFloat(m[1], 64); err == nil && ps > 0 {
			pageSize = ps
		}
	}
	pages := map[string]float64{}
	for _, line := range strings.Split(vmOut, "\n") {
		if m := reVMStat.FindStringSubmatch(strings.TrimSpace(line)); len(m) == 3 {
			if v, err := strconv.ParseFloat(m[2], 64); err == nil {
				pages[strings.TrimSpace(m[1])] = v
			}
		}
	}
	usedBytes := (pages["Pages active"] + pages["Pages wired down"] + pages["Pages occupied by compressor"]) * pageSize
	if totalBytes > 0 && usedBytes > 0 {
		t.MemUsedGB = math.Round((usedBytes/(1024*1024*1024))*10) / 10
		t.MemPercent = math.Round((usedBytes/totalBytes)*1000) / 10
	}

	var b BatteryInfo
	enrichBatteryFromIOReg(&b)
	t.BatteryPct = b.Percent
	t.BatteryTempC = b.TemperatureC
	t.BatteryPowerW = b.PowerWatts
	t.IsCharging = b.IsCharging
	t.ExternalPower = b.ExternalPower
	t.UptimeText = formatUptime(getUptimeSeconds())
	return t
}
