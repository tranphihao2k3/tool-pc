//go:build !darwin

package main

import (
	"math"
	"runtime"
	"time"
)

func CollectHardwareReport(version string) *HardwareReport {
	r := &HardwareReport{
		Version:     version,
		CollectedAt: time.Now().Format("02/01/2006 15:04:05"),
		Platform:    "macOS (Demo trên " + runtime.GOOS + ")",
		Arch:        "arm64",
		IsMock:      true,
		System: SystemInfo{
			ModelName:       "MacBook Air 13-inch (M4 Demo)",
			ModelIdentifier: "Mac16,12",
			SerialNumber:    "C02DEMO12345",
			OSVersion:       "15.3.1",
			OSBuild:         "24D70",
			Hostname:        "MacBook-Air-M4.local",
			UptimeSeconds:   18420,
			UptimeText:      formatUptime(18420),
			ActivationLock:  "Tắt (An toàn)",
		},
		Security: SecurityInfo{
			MDMStatus:      "clean",
			MDMDetail:      "Không DEP · Không MDM · File hosts sạch",
			ICloudStatus:   "clean",
			FindMyStatus:   "off",
			ActivationLock: "disabled",
			FileVault:      "Tắt",
			SIP:            "Bật",
		},
		CPU: CPUInfo{
			Brand:        "Apple M4",
			Chip:         "Apple M4",
			Architecture: "Apple Silicon (ARM64)",
			PhysicalCore: 10,
			LogicalCore:  10,
		},
		Memory: MemoryInfo{
			TotalGB: 16,
			Type:    "Unified Memory",
		},
		Battery: BatteryInfo{
			Present:       true,
			Percent:       88,
			CycleCount:    12,
			DesignCycle:   1000,
			HealthPercent: 100.0,
			Condition:     "Normal",
			StateText:     "Đang dùng pin",
		},
		GPUs: []GPUInfo{
			{Name: "Apple M4", Vendor: "Apple", Cores: "10", Metal: "Metal 3"},
		},
		Displays: []DisplayInfo{
			{Name: "Color LCD (Liquid Retina)", Resolution: "2560 x 1664", BuiltIn: true, Retina: true},
		},
		ScreenCheck: ScreenCheck{
			Status:        "good",
			Verdict:       "Màn hình Zin (Có True Tone & Cảm biến ánh sáng)",
			TrueToneState: "Có hỗ trợ (Đang bật)",
			AmbientSensor: true,
			BuiltInName:   "Color LCD (Liquid Retina)",
			Resolution:    "2560 x 1664",
			Retina:        true,
			Note:          "True Tone và cảm biến ánh sáng hoạt động bình thường.",
		},
		Storage: []StorageInfo{
			{Name: "APPLE SSD AP0256Z", VolumeName: "Macintosh HD", MountPoint: "/", TotalGB: 256, FreeGB: 184, UsedGB: 72, UsedPercent: 28.1, SmartStatus: "Verified"},
		},
	}
	r.PlainText = buildPlainTextReport(r)
	return r
}

func CollectLiveTelemetry() *LiveTelemetry {
	sec := float64(time.Now().Unix() % 60)
	return &LiveTelemetry{
		Timestamp:  time.Now().UnixMilli(),
		CPUPercent: math.Round((10+6*math.Sin(sec/6))*10) / 10,
		MemUsedGB:  6.4,
		MemTotalGB: 16,
		MemPercent: 40,
		BatteryPct: 88,
		UptimeText: formatUptime(18420 + int64(sec)),
	}
}
