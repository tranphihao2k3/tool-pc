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

var appVersion = "v1.0.0-mac"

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
	fmt.Println("  LapLapCanTho.store — Kiem tra & Test MacBook")
	fmt.Println("====================================================")
	fmt.Println("Dang doc thong so phan cung MacBook...")

	// Warm up hardware report before opening browser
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
		live := CollectLiveTelemetry()
		writeJSON(w, live)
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

	fmt.Printf("San sang! Giao dien dang chay tai: %s\n", url)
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
	b.WriteString("=== BÁO CÁO KIỂM TRA MACBOOK (LapLapCanTho.store) ===\n")
	b.WriteString(fmt.Sprintf("Thời gian: %s\n", r.CollectedAt))
	b.WriteString(fmt.Sprintf("Model: %s (%s)\n", r.System.ModelName, r.System.ModelIdentifier))
	if r.System.ModelNumber != "" {
		b.WriteString(fmt.Sprintf("Mã máy: %s\n", r.System.ModelNumber))
	}
	b.WriteString(fmt.Sprintf("Serial: %s\n", r.System.SerialNumber))
	b.WriteString(fmt.Sprintf("macOS: %s (%s)\n", r.System.OSVersion, r.System.OSBuild))
	chip := r.CPU.Chip
	if chip == "" {
		chip = r.CPU.Brand
	}
	b.WriteString(fmt.Sprintf("CPU / Chip: %s (%d nhân vật lý / %d luồng)\n", chip, r.CPU.PhysicalCore, r.CPU.LogicalCore))
	b.WriteString(fmt.Sprintf("RAM: %.0f GB %s\n", r.Memory.TotalGB, r.Memory.Type))
	for _, g := range r.GPUs {
		extra := ""
		if g.Cores != "" {
			extra = " (" + g.Cores + " nhân GPU)"
		} else if g.VRAM != "" {
			extra = " (" + g.VRAM + ")"
		}
		b.WriteString(fmt.Sprintf("GPU: %s%s\n", g.Name, extra))
	}
	for _, d := range r.Displays {
		tag := ""
		if d.Retina {
			tag = " [Retina]"
		}
		b.WriteString(fmt.Sprintf("Màn hình: %s — %s%s\n", d.Name, d.Resolution, tag))
	}
	for _, s := range r.Storage {
		b.WriteString(fmt.Sprintf("Ổ cứng: %s — %.0f GB (trống %.1f GB) | SMART: %s\n", s.Name, s.TotalGB, s.FreeGB, s.SmartStatus))
	}
	if r.Battery.Present {
		b.WriteString(fmt.Sprintf("Pin: Sức khỏe %.1f%% | Chu kỳ sạc: %d lần | Tình trạng: %s | Mức hiện tại: %d%%\n",
			r.Battery.HealthPercent, r.Battery.CycleCount, r.Battery.Condition, r.Battery.Percent))
	} else {
		b.WriteString("Pin: Máy bàn (Mac mini / iMac / Mac Studio)\n")
	}
	mdmLabel := "Không rõ"
	switch r.Security.MDMStatus {
	case "clean":
		mdmLabel = "Sạch (Không MDM / Không DEP)"
	case "enrolled":
		mdmLabel = "CÓ MDM / DEP (" + r.Security.MDMDetail + ")"
	}
	b.WriteString(fmt.Sprintf("MDM / DEP: %s\n", mdmLabel))
	b.WriteString(fmt.Sprintf("Activation Lock: %s | FileVault: %s | SIP: %s\n",
		r.Security.ActivationLock, r.Security.FileVault, r.Security.SIP))
	return b.String()
}
