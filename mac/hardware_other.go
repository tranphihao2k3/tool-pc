//go:build !darwin

package main

import (
	"math"
	"runtime"
	"time"
)

// Mock data for previewing the LapDoctor Mac UI on Windows/Linux without a MacBook.
func CollectHardwareReport(version string) *HardwareReport {
	r := &HardwareReport{
		Version:     version,
		CollectedAt: time.Now().Format("02/01/2006 15:04:05"),
		Platform:    "macOS (Chế độ xem trước trên " + runtime.GOOS + ")",
		Arch:        "arm64",
		IsMock:      true,
		System: SystemInfo{
			ModelName:       "MacBook Pro 14-inch (Demo)",
			ModelIdentifier: "Mac15,6",
			ModelNumber:     "MRX33SA/A",
			SerialNumber:    "C02DEMO12345",
			HardwareUUID:    "00000000-0000-4000-8000-DEMO00000001",
			OSVersion:       "15.3.1",
			OSBuild:         "24D70",
			Hostname:        "MacBook-Pro-Demo.local",
			UptimeSeconds:   18420,
			UptimeText:      formatUptime(18420),
			ActivationLock:  "Tắt (An toàn)",
		},
		Security: SecurityInfo{
			MDMStatus:      "clean",
			MDMDetail:      "Không đăng ký DEP, không quản lý MDM",
			FileVault:      "Tắt (Off)",
			SIP:            "Bật (Enabled)",
			Gatekeeper:     "Bật",
			ActivationLock: "disabled",
		},
		CPU: CPUInfo{
			Brand:        "Apple M3 Pro",
			Chip:         "Apple M3 Pro",
			Architecture: "Apple Silicon (ARM64)",
			PhysicalCore: 11,
			LogicalCore:  11,
			CoreDetail:   "proc 11:5:6 (5 hiệu năng, 6 tiết kiệm)",
		},
		Memory: MemoryInfo{
			TotalGB:      18,
			TotalBytes:   18 * 1024 * 1024 * 1024,
			Type:         "Unified Memory (LPDDR5)",
			Manufacturer: "Apple",
		},
		Battery: BatteryInfo{
			Present:         true,
			Percent:         86,
			CycleCount:      42,
			DesignCycle:     1000,
			DesignCapacity:  6075,
			MaxCapacity:     5954,
			CurrentCapacity: 5120,
			HealthPercent:   98.0,
			Condition:       "Normal",
			IsCharging:      false,
			ExternalPower:   false,
			AdapterWatts:    70,
			TemperatureC:    31.4,
			VoltageMV:       12150,
			AmperageMA:      -680,
			PowerWatts:      8.3,
			StateText:       "Đang dùng pin",
		},
		GPUs: []GPUInfo{
			{Name: "Apple M3 Pro", Vendor: "Apple", Cores: "14", Metal: "Metal 3", Bus: "Built-In"},
		},
		Displays: []DisplayInfo{
			{Name: "Color LCD (Liquid Retina XDR)", Resolution: "3024 x 1964", UIRes: "1512 x 982", Type: "Built-In Liquid Retina XDR Display", BuiltIn: true, Retina: true},
		},
		Storage: []StorageInfo{
			{Name: "APPLE SSD AP0512Z", VolumeName: "Macintosh HD", MountPoint: "/", TotalGB: 500.0, FreeGB: 312.4, UsedGB: 187.6, UsedPercent: 37.5, Protocol: "Apple Fabric", MediumType: "SSD", FileSystem: "APFS", SmartStatus: "Verified", DeviceModel: "APPLE SSD AP0512Z"},
		},
		Network: NetworkInfo{
			WifiInterface: "en0",
			WifiCard:      "Wi-Fi 6E (802.11ax)",
			WifiMAC:       "A4:83:E7:00:11:22",
			LocalIPs:      []string{"192.168.1.108 (en0)"},
		},
		Peripherals: PeriphInfo{
			Bluetooth:  "Apple Bluetooth 5.3 (On)",
			Cameras:    []string{"FaceTime HD Camera (1080p)"},
			AudioDevs:  []string{"MacBook Pro Speakers", "MacBook Pro Microphone"},
			USBDevices: []string{"Apple Internal Keyboard / Trackpad"},
		},
	}
	r.PlainText = buildPlainTextReport(r)
	return r
}

func CollectLiveTelemetry() *LiveTelemetry {
	sec := float64(time.Now().Unix() % 60)
	cpu := 12 + 8*math.Sin(sec/6)
	return &LiveTelemetry{
		Timestamp:     time.Now().UnixMilli(),
		CPUPercent:    math.Round(cpu*10) / 10,
		CPUUser:       math.Round(cpu*0.7*10) / 10,
		CPUSys:        math.Round(cpu*0.3*10) / 10,
		MemUsedGB:     7.8,
		MemTotalGB:    18.0,
		MemPercent:    43.3,
		BatteryPct:    86,
		BatteryTempC:  31.4,
		BatteryPowerW: 8.3,
		IsCharging:    false,
		ExternalPower: false,
		UptimeSeconds: 18420 + int64(sec),
		UptimeText:    formatUptime(18420 + int64(sec)),
	}
}
