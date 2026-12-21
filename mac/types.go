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
	ScreenCheck ScreenCheck   `json:"screenCheck"`
	GPUs        []GPUInfo     `json:"gpus"`
	Storage     []StorageInfo `json:"storage"`
	PlainText   string        `json:"plainText"`
}

type SystemInfo struct {
	ModelName       string `json:"modelName"`
	ModelIdentifier string `json:"modelIdentifier"`
	ModelNumber     string `json:"modelNumber"`
	SerialNumber    string `json:"serialNumber"`
	OSVersion       string `json:"osVersion"`
	OSBuild         string `json:"osBuild"`
	Hostname        string `json:"hostname"`
	UptimeSeconds   int64  `json:"uptimeSeconds"`
	UptimeText      string `json:"uptimeText"`
	ActivationLock  string `json:"activationLock"`
}

type SecurityInfo struct {
	MDMStatus      string   `json:"mdmStatus"` // "clean" | "enrolled" | "bypass" | "unknown"
	MDMDetail      string   `json:"mdmDetail"`
	DEPEnrolled    bool     `json:"depEnrolled"`
	MDMEnrolled    bool     `json:"mdmEnrolled"`
	HostsBlocked   []string `json:"hostsBlocked"`
	CloudRecord    bool     `json:"cloudRecord"`
	ICloudStatus   string   `json:"icloudStatus"`   // "clean" | "signed_in" | "unknown"
	ICloudAccounts []string `json:"icloudAccounts"` // signed-in Apple IDs on Mac
	FindMyStatus   string   `json:"findMyStatus"`   // "off" | "on" | "unknown"
	ActivationLock string   `json:"activationLock"` // "disabled" | "enabled" | "unknown"
	FileVault      string   `json:"fileVault"`
	SIP            string   `json:"sip"`
}

type ScreenCheck struct {
	Status        string `json:"status"` // "good" | "warn" | "info"
	Verdict       string `json:"verdict"`
	TrueToneState string `json:"trueToneState"`
	AmbientSensor bool   `json:"ambientSensor"`
	BuiltInName   string `json:"builtInName"`
	Resolution    string `json:"resolution"`
	Retina        bool   `json:"retina"`
	Note          string `json:"note"`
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
	TotalGB      float64 `json:"totalGb"`
	TotalBytes   uint64  `json:"totalBytes"`
	Type         string  `json:"type"`
	Manufacturer string  `json:"manufacturer"`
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
	Name   string `json:"name"`
	Vendor string `json:"vendor"`
	Cores  string `json:"cores"`
	VRAM   string `json:"vram"`
	Metal  string `json:"metal"`
}

type DisplayInfo struct {
	Name       string `json:"name"`
	Resolution string `json:"resolution"`
	UIRes      string `json:"uiResolution"`
	Type       string `json:"type"`
	BuiltIn    bool   `json:"builtIn"`
	Retina     bool   `json:"retina"`
}

type StorageInfo struct {
	Name        string  `json:"name"`
	VolumeName  string  `json:"volumeName"`
	MountPoint  string  `json:"mountPoint"`
	TotalGB     float64 `json:"totalGb"`
	FreeGB      float64 `json:"freeGb"`
	UsedGB      float64 `json:"usedGb"`
	UsedPercent float64 `json:"usedPercent"`
	Protocol    string  `json:"protocol"`
	MediumType  string  `json:"mediumType"`
	FileSystem  string  `json:"fileSystem"`
	SmartStatus string  `json:"smartStatus"`
	DeviceModel string  `json:"deviceModel"`
}

type LiveTelemetry struct {
	Timestamp     int64   `json:"timestamp"`
	CPUPercent    float64 `json:"cpuPercent"`
	MemUsedGB     float64 `json:"memUsedGb"`
	MemTotalGB    float64 `json:"memTotalGb"`
	MemPercent    float64 `json:"memPercent"`
	BatteryPct    int     `json:"batteryPercent"`
	BatteryTempC  float64 `json:"batteryTempC"`
	BatteryPowerW float64 `json:"batteryPowerW"`
	IsCharging    bool    `json:"isCharging"`
	ExternalPower bool    `json:"externalPower"`
	UptimeText    string  `json:"uptimeText"`
}
