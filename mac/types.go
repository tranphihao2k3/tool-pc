package main

type HardwareReport struct {
	Version     string        `json:"version"`
	CollectedAt string        `json:"collectedAt"`
	Platform    string        `json:"platform"`
	Arch        string        `json:"arch"`
	IsMock      bool          `json:"isMock"`
	System      SystemInfo    `json:"system"`
	Security    SecurityInfo  `json:"security"`
	CPU         CPUInfo       `json:"cpu"`
	Memory      MemoryInfo    `json:"memory"`
	Battery     BatteryInfo   `json:"battery"`
	Displays    []DisplayInfo `json:"displays"`
	GPUs        []GPUInfo     `json:"gpus"`
	Storage     []StorageInfo `json:"storage"`
	Network     NetworkInfo   `json:"network"`
	Peripherals PeriphInfo    `json:"peripherals"`
	PlainText   string        `json:"plainText"`
}

type SystemInfo struct {
	ModelName        string `json:"modelName"`
	ModelIdentifier  string `json:"modelIdentifier"`
	ModelNumber      string `json:"modelNumber"`
	SerialNumber     string `json:"serialNumber"`
	HardwareUUID     string `json:"hardwareUuid"`
	OSVersion        string `json:"osVersion"`
	OSBuild          string `json:"osBuild"`
	Hostname         string `json:"hostname"`
	UptimeSeconds    int64  `json:"uptimeSeconds"`
	UptimeText       string `json:"uptimeText"`
	ActivationLock   string `json:"activationLock"`
}

type SecurityInfo struct {
	MDMStatus      string `json:"mdmStatus"`      // "clean" | "enrolled" | "unknown"
	MDMDetail      string `json:"mdmDetail"`
	DEPEnrolled    bool   `json:"depEnrolled"`
	MDMEnrolled    bool   `json:"mdmEnrolled"`
	FileVault      string `json:"fileVault"`
	SIP            string `json:"sip"`
	Gatekeeper     string `json:"gatekeeper"`
	ActivationLock string `json:"activationLock"` // "disabled" | "enabled" | "unknown"
}

type CPUInfo struct {
	Brand        string `json:"brand"`
	Chip         string `json:"chip"`
	Architecture string `json:"architecture"`
	PhysicalCore int    `json:"physicalCores"`
	LogicalCore  int    `json:"logicalCores"`
	CoreDetail   string `json:"coreDetail"`
}

type MemoryInfo struct {
	TotalGB      float64      `json:"totalGb"`
	TotalBytes   uint64       `json:"totalBytes"`
	Type         string       `json:"type"`
	Manufacturer string       `json:"manufacturer"`
	Slots        []MemorySlot `json:"slots"`
}

type MemorySlot struct {
	Name         string `json:"name"`
	Size         string `json:"size"`
	Type         string `json:"type"`
	Speed        string `json:"speed"`
	Manufacturer string `json:"manufacturer"`
	Status       string `json:"status"`
}

type BatteryInfo struct {
	Present         bool    `json:"present"`
	Percent         int     `json:"percent"`
	CycleCount      int     `json:"cycleCount"`
	DesignCycle     int     `json:"designCycle"`
	DesignCapacity  int     `json:"designCapacity"`
	MaxCapacity     int     `json:"maxCapacity"`
	CurrentCapacity int     `json:"currentCapacity"`
	HealthPercent   float64 `json:"healthPercent"`
	Condition       string  `json:"condition"`
	IsCharging      bool    `json:"isCharging"`
	ExternalPower   bool    `json:"externalPower"`
	AdapterWatts    int     `json:"adapterWatts"`
	AdapterName     string  `json:"adapterName"`
	TemperatureC    float64 `json:"temperatureC"`
	VoltageMV       int     `json:"voltageMv"`
	AmperageMA      int     `json:"amperageMa"`
	PowerWatts      float64 `json:"powerWatts"`
	StateText       string  `json:"stateText"`
}

type GPUInfo struct {
	Name       string `json:"name"`
	Vendor     string `json:"vendor"`
	Cores      string `json:"cores"`
	VRAM       string `json:"vram"`
	Metal      string `json:"metal"`
	Bus        string `json:"bus"`
}

type DisplayInfo struct {
	Name       string `json:"name"`
	Resolution string `json:"resolution"`
	UIRes      string `json:"uiResolution"`
	Type       string `json:"type"`
	BuiltIn    bool   `json:"builtIn"`
	Retina     bool   `json:"retina"`
	TrueTone   string `json:"trueTone"`
}

type StorageInfo struct {
	Name         string  `json:"name"`
	VolumeName   string  `json:"volumeName"`
	MountPoint   string  `json:"mountPoint"`
	TotalGB      float64 `json:"totalGb"`
	FreeGB       float64 `json:"freeGb"`
	UsedGB       float64 `json:"usedGb"`
	UsedPercent  float64 `json:"usedPercent"`
	Protocol     string  `json:"protocol"`
	MediumType   string  `json:"mediumType"`
	FileSystem   string  `json:"fileSystem"`
	SmartStatus  string  `json:"smartStatus"`
	DeviceModel  string  `json:"deviceModel"`
}

type NetworkInfo struct {
	WifiInterface string   `json:"wifiInterface"`
	WifiCard      string   `json:"wifiCard"`
	WifiMAC       string   `json:"wifiMac"`
	LocalIPs      []string `json:"localIps"`
}

type PeriphInfo struct {
	Bluetooth   string   `json:"bluetooth"`
	Cameras     []string `json:"cameras"`
	AudioDevs   []string `json:"audioDevices"`
	USBDevices  []string `json:"usbDevices"`
}

type LiveTelemetry struct {
	Timestamp     int64   `json:"timestamp"`
	CPUPercent    float64 `json:"cpuPercent"`
	CPUUser       float64 `json:"cpuUser"`
	CPUSys        float64 `json:"cpuSys"`
	MemUsedGB     float64 `json:"memUsedGb"`
	MemTotalGB    float64 `json:"memTotalGb"`
	MemPercent    float64 `json:"memPercent"`
	BatteryPct    int     `json:"batteryPercent"`
	BatteryTempC  float64 `json:"batteryTempC"`
	BatteryPowerW float64 `json:"batteryPowerW"`
	IsCharging    bool    `json:"isCharging"`
	ExternalPower bool    `json:"externalPower"`
	UptimeSeconds int64   `json:"uptimeSeconds"`
	UptimeText    string  `json:"uptimeText"`
}
