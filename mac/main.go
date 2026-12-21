package main

import (
	"context"
	_ "embed"
	"encoding/json"
	"flag"
	"fmt"
	"net"
	"net/http"
	"os"
	"os/exec"
	"os/signal"
	"runtime"
	"strings"
	"sync"
	"syscall"
	"time"
)

//go:embed ui/index.html
var embeddedUI []byte

var appVersion = "v1.2.23-mac"

type AppState struct {
	mu     sync.RWMutex
	report *HardwareReport
}

func (s *AppState) GetReport(refresh bool) *HardwareReport {
	s.mu.RLock()
	if !refresh && s.report != nil {
		rep := s.report
		s.mu.RUnlock()
		return rep
	}
	s.mu.RUnlock()

	rep := CollectHardwareReport(appVersion)
	s.mu.Lock()
	s.report = rep
	s.mu.Unlock()
	return rep
}

func main() {
	port := flag.Int("port", 0, "Local HTTP port (0 = auto)")
	noOpen := flag.Bool("no-open", false, "Do not automatically open browser")
	flag.Parse()

	state := &AppState{}

	fmt.Println("====================================================")
	fmt.Printf("  LapDoctor Mac %s (%s/%s)\n", appVersion, runtime.GOOS, runtime.GOARCH)
	fmt.Println("  LapLapCanTho.store — Bao Cao Nhanh & Test MacBook")
	fmt.Println("====================================================")
	fmt.Println("Dang quet cau hinh, man hinh True Tone, MDM & iCloud...")

	state.GetReport(true)

	addr := fmt.Sprintf("127.0.0.1:%d", *port)
	ln, err := net.Listen("tcp", addr)
	if err != nil {
		fmt.Fprintf(os.Stderr, "Loi khoi tao cong mang %s: %v\n", addr, err)
		os.Exit(1)
	}
	url := fmt.Sprintf("http://%s", ln.Addr().String())

	mux := http.NewServeMux()
	var srv *http.Server
	shutdownCh := make(chan struct{}, 1)

	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/" && r.URL.Path != "/index.html" {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		w.Header().Set("Cache-Control", "no-store")
		_, _ = w.Write(embeddedUI)
	})

	mux.HandleFunc("/api/info", func(w http.ResponseWriter, r *http.Request) {
		refresh := r.URL.Query().Get("refresh") == "1"
		rep := state.GetReport(refresh)
		writeJSON(w, rep)
	})

	mux.HandleFunc("/api/live", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, CollectLiveTelemetry())
	})

	mux.HandleFunc("/api/report", func(w http.ResponseWriter, r *http.Request) {
		rep := state.GetReport(false)
		w.Header().Set("Content-Type", "text/plain; charset=utf-8")
		_, _ = w.Write([]byte(rep.PlainText))
	})

	mux.HandleFunc("/api/shutdown", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			w.WriteHeader(http.StatusMethodNotAllowed)
			return
		}
		writeJSON(w, map[string]any{"ok": true})
		select {
		case shutdownCh <- struct{}{}:
		default:
		}
	})

	srv = &http.Server{
		Handler:           mux,
		ReadHeaderTimeout: 10 * time.Second,
	}

	go func() {
		if err := srv.Serve(ln); err != nil && err != http.ErrServerClosed {
			fmt.Fprintf(os.Stderr, "Server error: %v\n", err)
		}
	}()

	fmt.Printf("San sang! Giao dien dang mo tai: %s\n", url)
	fmt.Println("Nhan Ctrl+C trong Terminal (hoac bam 'Thoat tool' tren web) de dong.")

	if !*noOpen {
		openBrowser(url)
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)

	select {
	case <-sigCh:
		fmt.Println("\nDang dong LapDoctor Mac...")
	case <-shutdownCh:
		fmt.Println("\nNhan lenh thoat tu giao dien. Dang dong LapDoctor Mac...")
		time.Sleep(250 * time.Millisecond)
	}

	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	_ = srv.Shutdown(ctx)
}

func writeJSON(w http.ResponseWriter, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	_ = enc.Encode(v)
}

func openBrowser(url string) {
	var cmd *exec.Cmd
	switch runtime.GOOS {
	case "darwin":
		cmd = exec.Command("open", url)
	case "windows":
		cmd = exec.Command("rundll32", "url.dll,FileProtocolHandler", url)
	default:
		cmd = exec.Command("xdg-open", url)
	}
	_ = cmd.Start()
}

func formatUptime(sec int64) string {
	if sec <= 0 {
		return "0 phút"
	}
	d := sec / 86400
	h := (sec % 86400) / 3600
	m := (sec % 3600) / 60
	var parts []string
	if d > 0 {
		parts = append(parts, fmt.Sprintf("%d ngày", d))
	}
	if h > 0 {
		parts = append(parts, fmt.Sprintf("%d giờ", h))
	}
	if m > 0 || len(parts) == 0 {
		parts = append(parts, fmt.Sprintf("%d phút", m))
	}
	return strings.Join(parts, " ")
}

func buildPlainTextReport(r *HardwareReport) string {
	var b strings.Builder
	b.WriteString("=== BÁO CÁO NHANH MACBOOK (LapLapCanTho.store) ===\n")
	b.WriteString(fmt.Sprintf("Máy: %s (%s)\n", r.System.ModelName, r.System.ModelIdentifier))
	b.WriteString(fmt.Sprintf("Serial: %s\n", r.System.SerialNumber))

	chip := r.CPU.Chip
	if chip == "" {
		chip = r.CPU.Brand
	}
	gpuInfo := ""
	if len(r.GPUs) > 0 {
		if r.GPUs[0].Cores != "" {
			gpuInfo = fmt.Sprintf(" / %s nhân GPU", r.GPUs[0].Cores)
		} else {
			gpuInfo = " / GPU: " + r.GPUs[0].Name
		}
	}
	b.WriteString(fmt.Sprintf("Chip: %s (%d nhân CPU%s)\n", chip, r.CPU.PhysicalCore, gpuInfo))
	b.WriteString(fmt.Sprintf("RAM: %.0f GB (%s)\n", r.Memory.TotalGB, r.Memory.Type))
	if len(r.Storage) > 0 {
		s := r.Storage[0]
		b.WriteString(fmt.Sprintf("Ổ cứng: %.0f GB SSD (Trống %.0f GB | SMART: %s)\n", s.TotalGB, s.FreeGB, s.SmartStatus))
	}
	b.WriteString(fmt.Sprintf("Màn hình: %s | True Tone: %s | %s\n", r.ScreenCheck.Resolution, r.ScreenCheck.TrueToneState, r.ScreenCheck.Verdict))
	if r.Battery.Present {
		b.WriteString(fmt.Sprintf("Pin: %.1f%% sức khỏe | %d lần sạc (%s)\n", r.Battery.HealthPercent, r.Battery.CycleCount, r.Battery.Condition))
	}

	mdmText := "Sạch (Không MDM / Không Bypass)"
	switch r.Security.MDMStatus {
	case "enrolled":
		mdmText = "CÓ MDM / DEP!"
	case "bypass":
		mdmText = "NGHI NGỜ BYPASS MDM (Chặn hosts Apple)!"
	case "unknown":
		mdmText = "Không rõ"
	}
	b.WriteString(fmt.Sprintf("MDM / DEP: %s\n", mdmText))

	if len(r.Security.ICloudAccounts) > 0 {
		b.WriteString(fmt.Sprintf("iCloud trong máy: ĐANG ĐĂNG NHẬP (%s)\n", strings.Join(r.Security.ICloudAccounts, ", ")))
	} else {
		b.WriteString("iCloud trong máy: Sạch (Chưa đăng nhập)\n")
	}

	hiddenText := "Sạch (Activation Lock Tắt · Find My Tắt)"
	if r.Security.ActivationLock == "enabled" || r.Security.FindMyStatus == "on" {
		hiddenText = fmt.Sprintf("CẢNH BÁO (Activation Lock: %s | Find My: %s)", r.Security.ActivationLock, r.Security.FindMyStatus)
	}
	b.WriteString(fmt.Sprintf("iCloud ẩn / Find My: %s\n", hiddenText))
	b.WriteString(fmt.Sprintf("macOS: %s (%s)\n", r.System.OSVersion, r.System.OSBuild))
	return b.String()
}
