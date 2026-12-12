using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace CnfLauncher;

public partial class MainWindow : Window
{
    internal static readonly string CnfRoot = ResolveCnfRoot();

    private static string ResolveCnfRoot()
    {
        var beside = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(Path.Combine(beside, "bin", "launch.ps1")))
            return beside;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CNF-Larp");
    }
    private static readonly string LaunchPs1 = Path.Combine(CnfRoot, "bin", "launch.ps1");
    private static readonly string BuildTxt = Path.Combine(CnfRoot, "BUILD.txt");
    private static readonly string PlayLog = Path.Combine(CnfRoot, "logs", "play.log");
    private static readonly string TitleDataDir = Path.Combine(CnfRoot, "data", "7952987A");
    private static readonly string SettingsIni = Path.Combine(TitleDataDir, "settings.ini");
    private static readonly string MenuIni = Path.Combine(TitleDataDir, "menu_style.ini");
    private static readonly string OptionsIni = Path.Combine(CnfRoot, "options.ini");

    private bool _loading;
    private bool _running;
    private bool _updating;
    private bool _nrBusy;
    private int? _lastCrashExitCode;
    private ReleaseInfo? _availableUpdate;
    private HardwareProfile? _hardware;
    private Storyboard? _clockTick;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _hardware = HardwareAdvisor.Detect();
            ApplyHardwareLabels(_hardware);
            var hadSettingsBefore = File.Exists(SettingsIni);
            LoadFromDisk();
            // An update that could not finish leaves logs\update-failed.txt (tag|reason): say so once.
            ShowFailedUpdate();
            _clockTick = FindResource("KitCatClockTick") as Storyboard;
            _clockTick?.Begin(this, isControllable: true);

            var args = Environment.GetCommandLineArgs();
            var verifyUi = false;
            for (int i = 1; i < args.Length - 1; i++)
            {
                if (args[i] == "--verify-ui")
                {
                    verifyUi = true;
                    VerifyAndScreenshot(args[i + 1]);
                    Close();
                    break;
                }
                if (args[i] == "--test-update")
                {
                    verifyUi = true;
                    var outPath = args[i + 1];
                    _ = Task.Run(async () =>
                    {
                        var r = await Updater.CheckLatestReleaseAsync(BuildTxt);
                        var line = $"current={Updater.FormatVersion(r.CurrentVersion)} latest={r.Latest?.TagName ?? "none"} available={r.UpdateAvailable} error={r.Error ?? "none"} url={r.Latest?.HtmlUrl ?? "none"}";
                        File.WriteAllText(outPath, line + Environment.NewLine);
                        Dispatcher.Invoke(Close);
                    });
                    break;
                }
                if (args[i] == "--test-save")
                {
                    // Writes launch.ps1 / settings the way Play does (without starting anything); reports to <file>.
                    verifyUi = true;
                    string result;
                    try { SaveToDisk(); result = "saved; cold=" + IsPipelineCacheCold(out var n) + " cached=" + n; }
                    catch (Exception ex) { result = "failed: " + ex.Message; }
                    File.WriteAllText(args[i + 1], result + Environment.NewLine);
                    Close();
                    break;
                }
                if (args[i] == "--test-ps-error")
                {
                    // Parses a captured PowerShell stderr file the way Play does; writes the message to <file>.parsed.txt
                    verifyUi = true;
                    var input = args[i + 1];
                    File.WriteAllText(input + ".parsed.txt", (FirstPowerShellError(File.ReadAllText(input)) ?? "(none)") + Environment.NewLine);
                    Close();
                    break;
                }
                if (args[i] == "--test-fsr")
                {
                    // Checks bin\fsr, downloads what is missing the way the button does, checks again; reports to <file>.
                    verifyUi = true;
                    var outPath = args[i + 1];
                    _ = Task.Run(async () =>
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("root=" + CnfRoot);
                        sb.AppendLine("missing_before=" + string.Join(",", FsrLibraries.Missing(CnfRoot)));
                        try
                        {
                            var last = -1;
                            await FsrLibraries.DownloadMissingAsync(CnfRoot, new Progress<int>(p => last = p));
                            sb.AppendLine("download=ok");
                        }
                        catch (Exception ex) { sb.AppendLine("download=failed: " + ex.Message); }
                        sb.AppendLine("missing_after=" + string.Join(",", FsrLibraries.Missing(CnfRoot)));
                        File.WriteAllText(outPath, sb.ToString());
                        Dispatcher.Invoke(Close);
                    });
                    break;
                }
                if (args[i] == "--test-shader-cache")
                {
                    // Builds a throwaway cache in a temp folder, measures it, clears it the way the Cache button does
                    // (with a leftover aside folder of an earlier cut-short clear), and reports to <file>. The install's
                    // own cache is not touched.
                    verifyUi = true;
                    var outPath = args[i + 1];
                    var sb = new StringBuilder();
                    var temp = Path.Combine(Path.GetTempPath(), "cnf-shader-cache-test-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var dir = Path.Combine(temp, "cache", "shaders");
                        for (var d = 0; d < 3; d++)
                        {
                            var sub = Directory.CreateDirectory(Path.Combine(dir, $"{d:x2}"));
                            for (var f = 0; f < 4; f++) File.WriteAllBytes(Path.Combine(sub.FullName, new string((char)('a' + f), 62)), new byte[100]);
                        }
                        var leftover = Directory.CreateDirectory(Path.Combine(temp, "cache", "shaders-clearing-20000101000000", "00"));
                        File.WriteAllBytes(Path.Combine(leftover.FullName, "x"), new byte[50]);
                        File.SetAttributes(Path.Combine(dir, "00", new string('a', 62)), FileAttributes.ReadOnly);
                        var (files, bytes) = ShaderCache.Measure(dir);
                        sb.AppendLine($"measured={files} files {bytes} bytes");
                        var (removed, freed) = ShaderCache.Clear(dir);
                        sb.AppendLine($"cleared={removed} files {freed} bytes");
                        var left = Directory.EnumerateFileSystemEntries(Path.Combine(temp, "cache")).Select(Path.GetFileName);
                        sb.AppendLine("left_in_cache=" + string.Join(",", left));
                        sb.AppendLine((files == 12 && bytes == 1200 && removed == 13 && freed == 1250 && !left.Any()) ? "result=ok" : "result=FAILED");
                    }
                    catch (Exception ex) { sb.AppendLine("result=FAILED " + ex.Message); }
                    finally { try { Directory.Delete(temp, recursive: true); } catch { } }
                    File.WriteAllText(outPath, sb.ToString());
                    Close();
                    break;
                }
                if (args[i] == "--test-hw")
                {
                    verifyUi = true;
                    RunHardwareSelfTest(args[i + 1]);
                    Close();
                    break;
                }
            }
            if (!verifyUi)
            {
                if (!hadSettingsBefore && _hardware != null)
                {
                    Dispatcher.BeginInvoke(() => PromptAutoConfigure(isFirstRun: true));
                }
                _ = CheckForUpdatesAsync(silent: true);
            }
        };
    }

    private void VerifyAndScreenshot(string pngPath)
    {
        UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Width, (int)Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(RootCanvas);
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        using (var fs = File.Create(pngPath))
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            enc.Save(fs);
        }

        // Verify hit-testing for Minimize, Close, Play, and Belly clipping
        static string CheckHit(Visual root, FrameworkElement el)
        {
            var pt = el.TransformToAncestor(root).Transform(new Point(el.ActualWidth / 2, el.ActualHeight / 2));
            var hit = VisualTreeHelper.HitTest(root, pt)?.VisualHit;
            DependencyObject? cur = hit;
            while (cur != null)
            {
                if (ReferenceEquals(cur, el)) return $"OK ({pt.X:0},{pt.Y:0})";
                cur = VisualTreeHelper.GetParent(cur);
            }
            return $"BLOCKED at ({pt.X:0},{pt.Y:0}) by {hit?.GetType().Name ?? "null"}";
        }

        var report = new StringBuilder();
        report.AppendLine("MinimizeButton: " + CheckHit(RootCanvas, MinimizeButton));
        report.AppendLine("CloseButton:    " + CheckHit(RootCanvas, CloseButton));
        report.AppendLine("AutoConfigBtn:  " + CheckHit(RootCanvas, AutoConfigButton));
        report.AppendLine("PlayButton:     " + CheckHit(RootCanvas, PlayButton));
        report.AppendLine("UpdateButton:   " + CheckHit(RootCanvas, UpdateButton));
        report.AppendLine("BugButton:      " + CheckHit(RootCanvas, BugButton));
        report.AppendLine("DisplayModeBox: " + CheckHit(RootCanvas, DisplayModeBox));
        report.AppendLine("MenuStyleBox:   " + CheckHit(RootCanvas, MenuStyleBox));
        report.AppendLine("StreamingBox:   " + CheckHit(RootCanvas, StreamingBox));
        report.AppendLine("AntiLagBox:     " + CheckHit(RootCanvas, AntiLagBox));
        report.AppendLine("GameStatusPill: " + CheckHit(RootCanvas, GameStatusPill));
        report.AppendLine("CacheCold:      " + IsPipelineCacheCold(out var cachedNow) + " (" + cachedNow + " pipelines cached)");
        report.AppendLine("GameStatus:     " + GameStatusText.Text + " | missing: " + string.Join(", ", GameSetup.MissingInstallFiles()) + " | root: " + CnfRoot);
        var playBottom = PlayButton.TransformToAncestor(RootCanvas).Transform(new Point(0, PlayButton.ActualHeight)).Y;
        report.AppendLine($"PlayButton bottom Y={playBottom:0.0} (torso bottom=852, belly inner bottom~816)");
        File.WriteAllText(Path.ChangeExtension(pngPath, ".txt"), report.ToString());
    }

    private void DragZone_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void LoadFromDisk()
    {
        _loading = true;
        try
        {
            // Build info + compact detected hardware tag
            string buildLabel;
            if (File.Exists(BuildTxt))
            {
                var buildLine = File.ReadAllText(BuildTxt).Trim();
                var idx = buildLine.IndexOf(" - bin\\", StringComparison.OrdinalIgnoreCase);
                buildLabel = idx > 0 ? buildLine[..idx] : buildLine;
            }
            else
            {
                buildLabel = "CNF-KittyGasm";
            }
            if (_hardware != null && _hardware.VramGiB >= 1.0)
            {
                BuildInfoText.Text = $"{buildLabel}  •  {_hardware.ShortGpuLabel()}  •  {_hardware.DisplayWidth}×{_hardware.DisplayHeight}";
            }
            else
            {
                BuildInfoText.Text = buildLabel;
            }

            // Game folder / executable check (set in the setup popup)
            RefreshGameStatus();

            // Read launch.ps1 env vars
            var launchText = File.Exists(LaunchPs1) ? File.ReadAllText(LaunchPs1) : "";
            var displayMode = ReadPsEnv(launchText, "LARP_DISPLAY_MODE") ?? "borderless";
            var controls = ReadPsEnv(launchText, "LARP_CONTROLS") ?? "auto";
            var skipIntro = (ReadPsEnv(launchText, "LARP_SKIP_INTRO") ?? "1") == "1";
            var dsWorkersRaw = ReadPsEnv(launchText, "LARP_DSTORAGE_WORKERS");
            var preloadThreads = (ReadPsEnv(launchText, "LARP_PRELOAD_THREADS") ?? "").Trim();
            var antiLag = ReadPsEnv(launchText, "LARP_ANTILAG2") ?? "0";
            var hwRt = (ReadPsEnv(launchText, "LARP_HW_RT") ?? "1").Trim();

            SelectTag(DisplayModeBox, displayMode, "borderless");
            SelectTag(ControlsBox, controls, "auto");
            SkipIntroCheck.IsChecked = skipIntro;
            HwRtCheck.IsChecked = hwRt != "0"
                && !hwRt.Equals("off", StringComparison.OrdinalIgnoreCase)
                && !hwRt.Equals("false", StringComparison.OrdinalIgnoreCase)
                && !hwRt.Equals("no", StringComparison.OrdinalIgnoreCase);
            SelectTag(StreamingBox, InferStreamingTag(dsWorkersRaw), "auto");
            SelectTag(PipelineThreadsBox, preloadThreads, "");
            SelectTag(AntiLagBox, antiLag == "1" ? "1" : "0", "0");

            // Read settings.ini (safe console-stock fallbacks when keys are unset)
            var s = ParseIni(SettingsIni);
            SelectTag(ResolutionBox, Get(s, "resolution", "2560x1440"), "2560x1440");
            SelectTag(FrameRateBox, Get(s, "frame_rate", "30"), "30");

            var upscaler = Get(s, "upscaler", "fsr").ToLowerInvariant();
            var upMode = Get(s, "upscaler_mode", "quality").ToLowerInvariant();
            var scaleMode = Get(s, "scaling_mode", "2/3").ToLowerInvariant();
            var activePrefix = (_hardware?.Vendor == GpuVendor.Nvidia && HardwareAdvisor.HasDlssDll(CnfRoot)) ? "dlss" : "fsr";
            var upscalerTag = (upscaler == "fsr" || upscaler == "dlss")
                ? activePrefix + ":" + upMode
                : (scaleMode == "1/1" ? "off:1/1" : "off:2/3");
            SelectTag(UpscalerBox, upscalerTag, activePrefix + ":quality");

            var fg = Get(s, "frame_generation", "off").ToLowerInvariant();
            SelectTag(FrameGenBox, fg == "2x" ? "fsr2x" : "off", "off");
            // Intel XeSS frame generation is a launch.ps1 setting (LARP_XESS_FG): its swap chain is made at the start.
            var xessFg = ReadPsEnv(launchText, "LARP_XESS_FG") ?? "0";
            if (xessFg is "2" or "3" or "4") SelectTag(FrameGenBox, "xess" + xessFg + "x", "off");
            UpdateFrameGenEnabled();
            // DLSS 5 neural rendering (KittyGasm 2.0): larp loads DLSSNR-AMD's network when LARP_NR names it.
            NeuralCheck.IsChecked = (ReadPsEnv(launchText, "LARP_NR") ?? "").Length > 0;
            NeuralCheck.IsEnabled = true;
            SelectTag(NrScaleBox, NrScaleTag(ReadNrWorkingScale()), "1");
            NrScaleBox.IsEnabled = true;
            RefreshNrControls();

            var exp = Get(s, "exposure", "default");
            if (exp == "0" || exp == "0.0") exp = "default";
            SelectTag(ExposureBox, exp, "default");

            var refl = Get(s, "reflection_quality", "default").ToLowerInvariant();
            var wtess = Get(s, "water_tessellation_quality", "default").ToLowerInvariant();
            var waterTag = (refl == "ultra" || wtess == "ultra") ? "ultra"
                : (refl == "high" || wtess == "high") ? "high"
                : "default";
            SelectTag(WaterPresetBox, waterTag, "default");

            var mipBias = Get(s, "manual_mip_bias", "default");
            SharpTexCheck.IsChecked = mipBias.StartsWith("-", StringComparison.Ordinal);
            MotionBlurCheck.IsChecked = Get(s, "motion_blur", "off").Equals("on", StringComparison.OrdinalIgnoreCase);

            // Console & menu.ini
            var menu = ParseIni(MenuIni);
            SelectTag(ConsoleBox, Get(menu, "console", "series-x"), "series-x");
            SelectTag(MenuStyleBox, Get(menu, "see", "20"), "20");

            var resWarn = _hardware != null
                ? HardwareAdvisor.CheckResolutionWarning(_hardware, SelectedTag(ResolutionBox))
                : null;
            if (!string.IsNullOrEmpty(resWarn))
            {
                StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
                StatusText.Text = resWarn;
            }
            else
            {
                StatusText.Foreground = (Brush)FindResource("TextMuted");
                StatusText.Text = "Settings loaded from " + SettingsIni;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private bool RefreshGameStatus()
    {
        var missing = GameSetup.MissingInstallFiles();
        if (missing.Count > 0)
        {
            // The install itself is incomplete: say so first, the game paths do not matter yet.
            GameStatusText.Text = "✕ Install Incomplete";
            GameStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
            GameStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2A1320"));
            GameStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7F1D3A"));
            GameStatusPill.ToolTip = $"Missing from {CnfRoot}:\n  " + string.Join("\n  ", missing) + "\n\nClick for how to fix it.";
            PlayButton.IsEnabled = !_running && !_updating; // Play explains the problem instead of doing nothing
            return false;
        }

        var paths = GameSetup.Load();
        var ok = GameSetup.IsReady(paths);
        GameStatusText.Text = ok ? "✓ Game Ready" : "✕ Game Not Found";
        GameStatusText.Foreground = ok
            ? (Brush)FindResource("AccentGreen")
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
        GameStatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ok ? "#132A1F" : "#2A1320"));
        GameStatusPill.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ok ? "#1F5137" : "#7F1D3A"));
        GameStatusPill.ToolTip = (ok
            ? $"Game folder: {paths.GameDir}\nExecutable: {paths.GameExe}"
            : "The game folder or executable is missing.")
            + "\n\nClick to change the game folder / executable.";
        PlayButton.IsEnabled = ok && !_running && !_updating;
        return ok;
    }

    private void GameStatusPill_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // keep the kitty torso from starting a window drag
        var missing = GameSetup.MissingInstallFiles();
        if (missing.Count > 0) ShowInstallIncomplete(missing);
        else OpenGameSetup();
    }

    private void ShowInstallIncomplete(List<string> missing)
    {
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
        StatusText.Text = "Install incomplete: " + string.Join(", ", missing) + " missing.";
        var answer = MessageBox.Show(
            "CNF-KittyGasm is not fully installed in:\n" + CnfRoot + "\n\n" +
            "Missing:\n  " + string.Join("\n  ", missing) + "\n\n" +
            "This usually means only CnfLauncher.exe or the update zip was copied here, without the full package. " +
            "(The launcher uses its own folder when it has a bin\\launch.ps1 next to it, otherwise %LOCALAPPDATA%\\CNF-Larp.)\n\n" +
            "To fix it: download CNF-KittyGasm-vX.Y.Z-FULL.zip from the latest release, extract it, " +
            "and start CnfLauncher.exe from the extracted CNF-Larp folder.\n\n" +
            "Open the download page now?",
            "CNF-KittyGasm — Install Incomplete",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo(Updater.ReleasesPageUrl + "/latest") { UseShellExecute = true }); } catch { }
        }
    }

    /// <summary>Cached pipelines below which the cache counts as cold (the whole game has about 83,600).</summary>
    private const int WarmPipelineCount = 20_000;

    /// <summary>
    /// True while the pipeline cache is still being built: fewer than <see cref="WarmPipelineCount"/> blobs in the
    /// newest cache\pipelines\blobs-* folder. A driver or translator change starts a new folder, so it is cold again.
    /// </summary>
    internal static bool IsPipelineCacheCold(out int cached)
    {
        cached = 0;
        try
        {
            var dir = new DirectoryInfo(Path.Combine(CnfRoot, "cache", "pipelines"));
            if (!dir.Exists) return true;
            var newest = dir.GetDirectories("blobs-*").OrderByDescending(d => d.CreationTimeUtc).FirstOrDefault();
            if (newest == null) return true;
            foreach (var _ in Directory.EnumerateFiles(newest.FullName, "*", SearchOption.AllDirectories))
            {
                if (++cached >= WarmPipelineCount) return false;
            }
            return true;
        }
        catch
        {
            return false; // unknown: keep larp's own default (E-core placement)
        }
    }

    /// <summary>The message of a PowerShell error as written to stderr, without its "At line" / "+ ..." detail.</summary>
    private static string? FirstPowerShellError(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        var lines = new List<string>();
        foreach (var raw in stderr.Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length == 0) { if (lines.Count > 0) break; continue; }
            if (t.StartsWith("At ", StringComparison.Ordinal) || t.StartsWith("+", StringComparison.Ordinal)) break;
            lines.Add(t);
            if (lines.Count == 4) break;
        }
        var msg = string.Join(" ", lines);
        // "C:\path\launch.ps1 : message" -> "message"
        var cut = msg.IndexOf(".ps1 : ", StringComparison.OrdinalIgnoreCase);
        if (cut > 0) msg = msg[(cut + 7)..];
        return msg.Length > 600 ? msg[..600] + "…" : msg;
    }

    private bool OpenGameSetup()
    {
        if (_running || _updating) return false;
        var dlg = new GameSetupWindow(GameSetup.Load(), fromLauncher: true) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var saved = dlg.ShowDialog() == true;
        var ok = RefreshGameStatus();
        if (saved)
        {
            StatusText.Foreground = (Brush)FindResource(ok ? "AccentGreen" : "TextMuted");
            StatusText.Text = ok ? "✓ Game folder & executable saved." : "Game paths saved, but the game was not found.";
        }
        return ok;
    }

    private void UpscalerBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) UpdateFrameGenEnabled();
    }

    private void UpdateFrameGenEnabled()
    {
        var tag = SelectedTag(UpscalerBox);
        var isOff = tag.StartsWith("off:", StringComparison.OrdinalIgnoreCase);
        FrameGenBox.IsEnabled = !isOff;
        if (isOff) SelectTag(FrameGenBox, "off", "off");
        RefreshFsrNotice();
    }

    private void FrameGenBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) RefreshFsrNotice();
    }

    // ---- AMD FSR files (bin\fsr) -------------------------------------------------------------------------------
    // The package does not carry AMD's FidelityFX DLLs. Without them an FSR choice silently runs the game's own
    // upscaler, so the launcher says so and offers the same verified download configure.cmd does.

    private bool _fsrDownloading;

    /// <summary>The Intel XeSS frame generation multiplier picked ("2" to "4"), or "0" when it is not.</summary>
    private string XessMultiplier()
    {
        if (UpscalerBox == null || FrameGenBox == null) return "0";
        if (SelectedTag(UpscalerBox).StartsWith("off:", StringComparison.OrdinalIgnoreCase)) return "0";
        return SelectedTag(FrameGenBox) switch { "xess2x" => "2", "xess3x" => "3", "xess4x" => "4", _ => "0" };
    }

    /// <summary>Where the 2.0 package keeps DLSSNR-AMD's network for larp (DLSS 5 neural rendering).</summary>
    private string NrDll => Path.Combine(CnfRoot, "bin", "dlssnr", "kgnr.dll");

    /// <summary>Where the network reads DLSS 5's model, made from the player's own nvngx_dlssnr.dll.</summary>
    private static string NrData => Path.Combine(CnfRoot, "bin", "dlssnr", "dlssnr-amd");

    /// <summary>DLSSNR-AMD's settings file; its [DlssNr] WorkingScale is the size the network works at.</summary>
    private static string NrIni => Path.Combine(CnfRoot, "bin", "dlssnr", "dlssnr-amd.ini");

    private static readonly Regex NrWorkingScaleLine = new(@"^(\s*WorkingScale\s*=)[^\r\n]*", RegexOptions.Multiline);

    private static double ReadNrWorkingScale()
    {
        try
        {
            var m = NrWorkingScaleLine.Match(File.Exists(NrIni) ? File.ReadAllText(NrIni) : "");
            if (m.Success && double.TryParse(m.Value[m.Groups[1].Length..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
        }
        catch (IOException) { }
        return 1.0;
    }

    /// <summary>The picker's step nearest a WorkingScale.</summary>
    private static string NrScaleTag(double v) => v < 0.375 ? "0.25" : v < 0.625 ? "0.5" : v < 0.875 ? "0.75" : "1";

    private static void WriteNrWorkingScale(string tag)
    {
        if (!File.Exists(NrIni) || !double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return;
        var text = File.ReadAllText(NrIni);
        var m = NrWorkingScaleLine.Match(text);
        if (!m.Success) return;
        var line = m.Groups[1].Value + v.ToString("0.000", CultureInfo.InvariantCulture);
        if (line == m.Value) return;
        File.WriteAllText(NrIni, text[..m.Index] + line + text[(m.Index + m.Length)..], new UTF8Encoding(false));
    }

    /// <summary>DLSSNR-AMD's model extractor: nvngx_dlssnr.dll in, dlssnr.bin / dlssnr-small.bin out.</summary>
    private static string NrExtractor => Path.Combine(CnfRoot, "bin", "dlssnr", "model-tools", "dlssnr_extract_model.exe");

    /// <summary>Whether DLSS 5's model is there (the new model, or the old one the network falls back to).</summary>
    private static bool NrModelPresent() =>
        File.Exists(Path.Combine(NrData, "dlssnr-small.bin")) || File.Exists(Path.Combine(NrData, "dlssnr.bin"));

    /// <summary>Updates visibility, status badge, and enabled state of the DLSS 5 runtime buttons.</summary>
    private void RefreshNrControls()
    {
        if (NrRuntimeBar == null) return;
        var checkedOn = NeuralCheck.IsChecked == true;
        NrRuntimeBar.Visibility = checkedOn ? Visibility.Visible : Visibility.Collapsed;
        var busy = _nrBusy || _running;
        NrDownloadRuntimeButton.IsEnabled = !busy;
        NrInjectRuntimeButton.IsEnabled = !busy;
        if (!checkedOn) return;

        if (NrModelPresent())
        {
            NrModelBadge.Foreground = (Brush)FindResource("AccentGreen");
            NrModelBadge.Text = "✓ Model ready";
        }
        else if (File.Exists(NrLibraries.RuntimePath(CnfRoot)))
        {
            NrModelBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#93C5FD"));
            NrModelBadge.Text = "Runtime ready — inject";
        }
        else
        {
            NrModelBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
            NrModelBadge.Text = "⚠ Runtime needed";
        }
    }

    private async void NeuralCheck_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        RefreshNrControls();
        if (!await EnsureNrFilesAsync())
        {
            NeuralCheck.IsChecked = false;
            RefreshNrControls();
            return;
        }
        RefreshNrControls();
        if (!NrModelPresent())
        {
            StatusText.Foreground = (Brush)FindResource("TextMuted");
            StatusText.Text = File.Exists(NrLibraries.RuntimePath(CnfRoot))
                ? "DLSS 5 program ready — click Find & Inject Runtime to set up the model."
                : "DLSS 5 program ready — click Download Runtime, then Find & Inject Runtime.";
        }
    }

    private void NeuralCheck_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        RefreshNrControls();
    }

    private async void NrDownloadRuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nrBusy || _running) return;
        _nrBusy = true;
        NeuralCheck.IsEnabled = false;
        PlayButton.IsEnabled = false;
        RefreshNrControls();
        StatusText.Foreground = (Brush)FindResource("TextMuted");
        StatusText.Text = $"Downloading {NrLibraries.RuntimeFileName}…";
        try
        {
            var progress = new Progress<string>(msg => StatusText.Text = msg);
            var saved = await NrLibraries.DownloadRuntimeAsync(CnfRoot, progress);
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = $"✓ Downloaded {Path.GetFileName(saved)} — click Find & Inject Runtime.";
        }
        catch (Exception ex)
        {
            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
            StatusText.Text = "✕ Runtime download failed: " + ex.Message.Split('\n')[0];
        }
        finally
        {
            _nrBusy = false;
            NeuralCheck.IsEnabled = true;
            RefreshNrControls();
            if (!_running) RefreshGameStatus();
        }
    }

    private async void NrInjectRuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nrBusy || _running) return;
        if (!await EnsureNrFilesAsync()) return;
        await InjectNrModelFromDialogAsync();
        RefreshNrControls();
    }

    /// <summary>
    /// DLSS 5 on without its program files (an update from v1.x brings only larp and the launcher): downloads
    /// them from this project's GitHub release, checked against SHA-256 before use. True when bin\dlssnr\kgnr.dll is there.
    /// </summary>
    private async Task<bool> EnsureNrFilesAsync()
    {
        var hasDll = File.Exists(NrDll);
        var hasExtractor = NrLibraries.IsExtractorCurrent(CnfRoot);
        if (hasDll && hasExtractor) return true;
        if (_nrBusy) return false;
        _nrBusy = true;
        NeuralCheck.IsEnabled = false;
        PlayButton.IsEnabled = false;
        RefreshNrControls();
        StatusText.Foreground = (Brush)FindResource("TextMuted");
        try
        {
            if (hasDll)
            {
                StatusText.Text = "Updating DLSS 5 model extractor… 0%";
                var progress = new Progress<int>(p => StatusText.Text = $"Updating DLSS 5 model extractor… {p}%");
                await NrLibraries.DownloadExtractorAsync(CnfRoot, progress);
                StatusText.Foreground = (Brush)FindResource("AccentGreen");
                StatusText.Text = "✓ DLSS 5 model extractor updated — verified by SHA-256.";
                return File.Exists(NrDll) && File.Exists(NrExtractor);
            }
            StatusText.Text = $"Downloading DLSS 5 for AMD ({NrLibraries.DownloadSize})… 0%";
            var zipProgress = new Progress<int>(p => StatusText.Text = $"Downloading DLSS 5 for AMD ({NrLibraries.DownloadSize})… {p}%");
            await NrLibraries.DownloadAsync(CnfRoot, zipProgress);
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = "✓ DLSS 5 for AMD installed — checked against the release's file.";
            return File.Exists(NrDll) && File.Exists(NrExtractor);
        }
        catch (Exception ex)
        {
            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
            StatusText.Text = "✕ DLSS 5 download failed: " + ex.Message.Split('\n')[0];
            return false;
        }
        finally
        {
            _nrBusy = false;
            NeuralCheck.IsEnabled = true;
            RefreshNrControls();
            if (!_running) RefreshGameStatus();
        }
    }

    /// <summary>
    /// Ensures DLSS 5's extracted model is present before launch; if missing, asks the user to locate nvngx_dlssnr.dll.
    /// </summary>
    private async Task<bool> EnsureNrModelAsync()
    {
        if (NrModelPresent()) return true;
        return await InjectNrModelFromDialogAsync();
    }

    /// <summary>
    /// Prompts for nvngx_dlssnr.dll (pre-selecting nvidia-dlss\nvngx_dlssnr.dll when downloaded) and runs the
    /// extractor to build the model in bin\dlssnr\dlssnr-amd. True when the model is ready.
    /// </summary>
    private async Task<bool> InjectNrModelFromDialogAsync()
    {
        if (!File.Exists(NrExtractor))
        {
            MessageBox.Show("DLSS 5's model extractor is missing:\n" + NrExtractor,
                "CNF-KittyGasm — DLSS 5", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "DLSS 5 Neural Rendering: select nvngx_dlssnr.dll to inject",
            Filter = "DLSS 5 Neural Rendering (nvngx_dlssnr.dll)|nvngx_dlssnr.dll|DLL files (*.dll)|*.dll",
            CheckFileExists = true,
        };
        foreach (var guess in new[]
                 {
                     Path.Combine(CnfRoot, "nvidia-dlss"),
                     @"C:\Program Files (x86)\Steam\steamapps\common\War Thunder\win64",
                 })
        {
            if (File.Exists(Path.Combine(guess, "nvngx_dlssnr.dll"))) { dialog.InitialDirectory = guess; dialog.FileName = "nvngx_dlssnr.dll"; break; }
        }
        if (dialog.ShowDialog(this) != true) return false;

        var previous = StatusText.Text;
        StatusText.Foreground = (Brush)FindResource("TextMuted");
        StatusText.Text = "Injecting DLSS 5 runtime from " + Path.GetFileName(dialog.FileName) + "…";
        _nrBusy = true;
        NeuralCheck.IsEnabled = false;
        PlayButton.IsEnabled = false;
        RefreshNrControls();
        string output;
        int code;
        try
        {
            Directory.CreateDirectory(NrData);
            var start = new ProcessStartInfo(NrExtractor)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(dialog.FileName);
            start.ArgumentList.Add(NrData);
            using var p = Process.Start(start) ?? throw new InvalidOperationException("the model tool did not start");
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            output = ((await stdout) + (await stderr)).Trim();
            code = p.ExitCode;
        }
        catch (Exception ex)
        {
            output = ex.Message;
            code = -1;
        }
        finally
        {
            _nrBusy = false;
            NeuralCheck.IsEnabled = true;
            RefreshNrControls();
            if (!_running) RefreshGameStatus();
        }
        if (code == 0 && NrModelPresent())
        {
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = "✓ DLSS 5 runtime injected from " + dialog.FileName;
            RefreshNrControls();
            return true;
        }
        StatusText.Text = previous;
        var lines = output.Split('\n');
        MessageBox.Show("That file could not be used for DLSS 5:\n\n" + string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 8))) +
                        "\n\nPick nvngx_dlssnr.dll (version 310.8 or 310.9.16), or click Download Runtime first.",
            "CNF-KittyGasm — DLSS 5", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>Whether the picked settings use AMD FSR (an FSR 4 upscaler mode or FSR frame generation).</summary>
    private bool FsrWanted()
    {
        if (UpscalerBox == null || FrameGenBox == null) return false;
        var up = SelectedTag(UpscalerBox);
        if (up.StartsWith("fsr:", StringComparison.OrdinalIgnoreCase)) return true;
        return SelectedTag(FrameGenBox) == "fsr2x" && !up.StartsWith("off:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Shows the warning and download button in place of the status line while FSR is picked and missing.</summary>
    private void RefreshFsrNotice()
    {
        if (FsrNotice == null) return;
        // (Not over a crash message: the Bug hint after a crash stays readable.)
        var show = _fsrDownloading
            || (!_running && _lastCrashExitCode == null && FsrWanted() && FsrLibraries.Missing(CnfRoot).Count > 0);
        // Intel XeSS frame generation picked without Intel's files: said the same way, with Intel's download.
        var xessMissing = !show && XessWantedAndMissing();
        FsrNotice.Visibility = show || xessMissing ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Visibility = show || xessMissing ? Visibility.Collapsed : Visibility.Visible;
        if (xessMissing && !_fsrDownloading)
        {
            FsrNoticeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
            FsrNoticeText.Text = "⚠ Intel XeSS isn't installed — no frame generation until it is.";
            FsrDownloadButton.Content = $"⬇ Get Intel XeSS ({XessLibraries.DownloadSize})";
            FsrDownloadButton.IsEnabled = true;
        }
        else if (show && !_fsrDownloading)
        {
            FsrNoticeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
            FsrNoticeText.Text = "⚠ AMD FSR isn't installed — the game will use its own upscaler.";
            FsrDownloadButton.Content = $"⬇ Get AMD FSR ({FsrLibraries.DownloadSize})";
            FsrDownloadButton.IsEnabled = true;
        }
    }

    private async void FsrDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        // One notice for both: AMD's files first when they are wanted and missing, then Intel's.
        if (FsrWanted() && FsrLibraries.Missing(CnfRoot).Count > 0) await DownloadFsrAsync();
        else if (XessWantedAndMissing()) await DownloadXessAsync();
    }

    /// <summary>Whether Intel XeSS frame generation is picked and its files are not in bin\xess.</summary>
    private bool XessWantedAndMissing()
        => !_running && _lastCrashExitCode == null && XessMultiplier() != "0" && XessLibraries.Missing(CnfRoot).Count > 0;

    /// <summary>Downloads Intel's XeSS frame generation files into bin\xess. True once both are there and verified.</summary>
    private async Task<bool> DownloadXessAsync()
    {
        if (_fsrDownloading) return false;
        _fsrDownloading = true;
        PlayButton.IsEnabled = false;
        FsrDownloadButton.IsEnabled = false;
        FsrNotice.Visibility = Visibility.Visible;
        StatusText.Visibility = Visibility.Collapsed;
        FsrNoticeText.Foreground = (Brush)FindResource("TextMuted");
        FsrNoticeText.Text = "Downloading Intel XeSS from Intel's GitHub… 0%";
        try
        {
            var progress = new Progress<int>(p => FsrNoticeText.Text = $"Downloading Intel XeSS from Intel's GitHub… {p}%");
            await XessLibraries.DownloadMissingAsync(CnfRoot, progress);
            _fsrDownloading = false;
            RefreshFsrNotice();
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = "✓ Intel XeSS installed (SDK 3.0.2 frame generation) — checked against Intel's files.";
            return true;
        }
        catch (Exception ex)
        {
            _fsrDownloading = false;
            RefreshFsrNotice();
            FsrNotice.Visibility = Visibility.Visible;
            StatusText.Visibility = Visibility.Collapsed;
            FsrNoticeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
            FsrNoticeText.Text = "✕ Intel XeSS download failed: " + ex.Message.Split('\n')[0];
            FsrDownloadButton.Content = "↻ Try again";
            FsrDownloadButton.IsEnabled = true;
            return false;
        }
        finally
        {
            _fsrDownloading = false;
            if (!_running) RefreshGameStatus();
        }
    }

    /// <summary>Downloads AMD's FSR files into bin\fsr. True once all of them are there and verified.</summary>
    private async Task<bool> DownloadFsrAsync()
    {
        if (_fsrDownloading) return false;
        _fsrDownloading = true;
        PlayButton.IsEnabled = false;
        FsrDownloadButton.IsEnabled = false;
        RefreshFsrNotice();
        FsrNoticeText.Foreground = (Brush)FindResource("TextMuted");
        FsrNoticeText.Text = "Downloading AMD FSR from AMD's GitHub… 0%";
        try
        {
            var progress = new Progress<int>(p => FsrNoticeText.Text = $"Downloading AMD FSR from AMD's GitHub… {p}%");
            await FsrLibraries.DownloadMissingAsync(CnfRoot, progress);
            _fsrDownloading = false;
            RefreshFsrNotice();
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = "✓ AMD FSR installed (upscaler 4.1.2, frame generation 4.0.2) — checked against AMD's files.";
            return true;
        }
        catch (Exception ex)
        {
            _fsrDownloading = false;
            RefreshFsrNotice();
            FsrNoticeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
            FsrNoticeText.Text = "✕ AMD FSR download failed: " + ex.Message.Split('\n')[0];
            FsrDownloadButton.Content = "↻ Try again";
            return false;
        }
        finally
        {
            _fsrDownloading = false;
            // Play's own rules again (greyed out while the game is not found, see RefreshGameStatus).
            if (!_running) RefreshGameStatus();
        }
    }

    /// <summary>
    /// Before Play: FSR picked but its files missing. Yes downloads them first, No plays on the game's own upscaler,
    /// Cancel goes back. True to go on with Play.
    /// </summary>
    private async Task<bool> EnsureFsrBeforePlayAsync()
    {
        if (!FsrWanted() || FsrLibraries.Missing(CnfRoot).Count == 0) return true;
        var answer = MessageBox.Show(
            "AMD FSR is picked in your settings, but its files aren't installed, so the game would use its own upscaler instead.\n\n" +
            $"Download AMD FSR now? ({FsrLibraries.DownloadSize}, AMD's signed files from AMD's own GitHub, checked before use)\n\n" +
            "Yes — download, then play\nNo — play without FSR\nCancel — go back",
            "CNF-KittyGasm — AMD FSR", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.No) return true;
        return await DownloadFsrAsync();
    }

    private void SaveToDisk()
    {
        var utf8 = new UTF8Encoding(false);

        // 1. Update launch.ps1
        if (File.Exists(LaunchPs1))
        {
            var text = File.ReadAllText(LaunchPs1);
            text = SetPsEnv(text, "LARP_DISPLAY_MODE", SelectedTag(DisplayModeBox));
            text = SetPsEnv(text, "LARP_CONTROLS", SelectedTag(ControlsBox));
            text = SetPsEnv(text, "LARP_SKIP_INTRO", SkipIntroCheck.IsChecked == true ? "1" : "0");
            var (dsWorkers, dsPrio) = ResolveStreamingPreset(SelectedTag(StreamingBox));
            text = SetPsEnv(text, "LARP_DSTORAGE_WORKERS", dsWorkers);
            text = SetPsEnv(text, "LARP_DSTORAGE_PRIORITY", dsPrio);
            text = SetPsEnv(text, "LARP_PRELOAD_THREADS", SelectedTag(PipelineThreadsBox));
            text = SetPsEnv(text, "LARP_ANTILAG2", SelectedTag(AntiLagBox) == "1" ? "1" : "0");
            text = SetPsEnv(text, "LARP_HW_RT", HwRtCheck.IsChecked == true ? "1" : "0");
            text = SetPsEnv(text, "LARP_XESS_FG", XessMultiplier());
            text = SetPsEnv(text, "LARP_NR", NeuralCheck.IsChecked == true && File.Exists(NrDll) && NrModelPresent() ? NrDll : "");
            // Earlier releases' 500 and 800 kept drawn pipelines become 1500 (an update keeps the old launch.ps1).
            if (ReadPsEnv(text, "LARP_KEEP_DRAWN_PIPELINES") is "500" or "800") text = SetPsEnv(text, "LARP_KEEP_DRAWN_PIPELINES", "1500");
            // Ensure v2.0.2/v2.1.0 launch.ps1 fixes reach users updating from earlier releases (where launch.ps1 is preserved).
            if (ReadPsEnv(text, "LARP_APU_AHEAD") == null) text = SetPsEnv(text, "LARP_APU_AHEAD", "1");
            // Remove legacy LARP_F16_SHORT='1' (dx.op.legacyF32ToF16 can cause occasional visual/video glitches on RDNA 4).
            text = Regex.Replace(
                text,
                @"^\s*(?:#[^\r\n]*half-precision[^\r\n]*\r?\n)?\s*\$env:LARP_F16_SHORT\s*=\s*['""]1['""][^\r\n]*\r?\n?",
                "",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (ReadPsEnv(text, "NR_VRAM_RESERVE_MB") == null) text = SetPsEnv(text, "NR_VRAM_RESERVE_MB", "256");
            if (ReadPsEnv(text, "NR_VRAM_LOW_MB") == null) text = SetPsEnv(text, "NR_VRAM_LOW_MB", "128");
            // Migrate legacy LARP_OWNED -> LARP_LICENSES (xstore.rs reads LARP_LICENSES for options.ini add-ons).
            text = Regex.Replace(
                text,
                @"\$env:LARP_OWNED\b",
                "$$env:LARP_LICENSES",
                RegexOptions.IgnoreCase);
            // Gate legacy unconditional --card-budget 11264 behind LARP_NR so 16 GB+ GPUs aren't starved when DLSS 5 is off.
            text = Regex.Replace(
                text,
                @"^(\s*)\$args_\s*\+=\s*@\('--card-budget',\s*'11264'\)",
                "$1if ($$env:LARP_NR) { $$args_ += @('--card-budget', '11264') }",
                RegexOptions.Multiline);
            // Past 2x off Intel's cards Intel's own checks are patched in memory (LARP_XESS_UNLOCK): only then.
            var xessUnlock = XessMultiplier() is "3" or "4" && _hardware?.Vendor != GpuVendor.Intel;
            text = SetPsEnv(text, "LARP_XESS_UNLOCK", xessUnlock ? "1" : "0");
            // Remove legacy LARP_WORKER_PLACEMENT overrides ('off'/'on') so larp uses its built-in default:
            // pipeline compile workers already burst across all cores, while DirectStorage/shadow/reaper stay on
            // E-cores on hybrid Intel CPUs. Preserve an explicit user-set 'always' if present.
            text = Regex.Replace(
                text,
                @"^\s*Set-Item\s+-Path\s+Env:LARP_WORKER_PLACEMENT\s+-Value\s+['""](?:off|on)['""][^\r\n]*\r?\n?",
                "",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
            text = Regex.Replace(
                text,
                @"^\s*\$env:LARP_WORKER_PLACEMENT\s*=\s*['""](?:off|on)['""][^\r\n]*\r?\n?",
                "",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
            File.WriteAllText(LaunchPs1, text, utf8);
        }

        // 1b. DLSS 5 scale (KittyGasm 2.0): WorkingScale in DLSSNR-AMD's own settings file.
        WriteNrWorkingScale(SelectedTag(NrScaleBox));

        // 2. Update settings.ini (preserving comments and untouched options)
        Directory.CreateDirectory(TitleDataDir);
        var ini = File.Exists(SettingsIni) ? File.ReadAllText(SettingsIni) : "";
        ini = SetIniValue(ini, "picture", "resolution", SelectedTag(ResolutionBox));
        ini = SetIniValue(ini, "picture", "frame_rate", SelectedTag(FrameRateBox));

        var upTag = SelectedTag(UpscalerBox);
        if (upTag.StartsWith("fsr:", StringComparison.OrdinalIgnoreCase)
            || upTag.StartsWith("dlss:", StringComparison.OrdinalIgnoreCase))
        {
            var colon = upTag.IndexOf(':');
            var engine = upTag[..colon].ToLowerInvariant();
            var mode = upTag[(colon + 1)..];
            ini = SetIniValue(ini, "picture", "upscaler", engine);
            ini = SetIniValue(ini, "picture", "upscaler_mode", mode);
            ini = SetIniValue(ini, "picture", "taa", "default");
        }
        else
        {
            var scale = upTag.Contains(':') ? upTag[(upTag.IndexOf(':') + 1)..] : "1/1";
            ini = SetIniValue(ini, "picture", "upscaler", "off");
            ini = SetIniValue(ini, "picture", "scaling_mode", scale);
            ini = SetIniValue(ini, "picture", "taa", "1");
        }

        var fgTag = SelectedTag(FrameGenBox);
        if (fgTag == "fsr2x" && !upTag.StartsWith("off:", StringComparison.OrdinalIgnoreCase))
        {
            ini = SetIniValue(ini, "picture", "frame_generation", "2x");
            ini = SetIniValue(ini, "picture", "frame_generator", "fsr");
        }
        else
        {
            ini = SetIniValue(ini, "picture", "frame_generation", "off");
            ini = SetIniValue(ini, "picture", "frame_generator", "default");
        }

        ini = SetIniValue(ini, "picture", "exposure", SelectedTag(ExposureBox));
        ini = SetIniValue(ini, "picture", "motion_blur", MotionBlurCheck.IsChecked == true ? "on" : "off");
        // Default depth_of_field to off (avoids blurriness) unless the user explicitly picked on/off in F10/settings.ini.
        if (!Regex.IsMatch(ini, @"^\s*depth_of_field\s*=\s*(?:on|off|1|0)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            ini = SetIniValue(ini, "picture", "depth_of_field", "off");
        ini = SetIniValue(ini, "untested", "manual_mip_bias", SharpTexCheck.IsChecked == true ? "-0.5" : "default");

        var water = SelectedTag(WaterPresetBox);
        if (water == "high")
        {
            ini = SetIniValue(ini, "untested", "reflection_quality", "high");
            ini = SetIniValue(ini, "untested", "water_quality", "default");
            ini = SetIniValue(ini, "untested", "water_lighting_quality", "high");
            ini = SetIniValue(ini, "untested", "water_simulation_quality", "high");
            ini = SetIniValue(ini, "untested", "water_surface_wave_sim_quality", "high");
            ini = SetIniValue(ini, "untested", "water_tessellation_quality", "high");
            ini = SetIniValue(ini, "untested", "water_reflection_ssr", "on");
            ini = SetIniValue(ini, "untested", "water_reflection_res_x", "1024");
            ini = SetIniValue(ini, "untested", "water_reflection_res_y", "512");
        }
        else if (water == "ultra")
        {
            ini = SetIniValue(ini, "untested", "reflection_quality", "ultra");
            ini = SetIniValue(ini, "untested", "water_quality", "ultra");
            ini = SetIniValue(ini, "untested", "water_lighting_quality", "ultra");
            ini = SetIniValue(ini, "untested", "water_simulation_quality", "ultra");
            ini = SetIniValue(ini, "untested", "water_surface_wave_sim_quality", "ultra");
            ini = SetIniValue(ini, "untested", "water_tessellation_quality", "ultra");
            ini = SetIniValue(ini, "untested", "water_reflection_ssr", "on");
            ini = SetIniValue(ini, "untested", "water_reflection_res_x", "2048");
            ini = SetIniValue(ini, "untested", "water_reflection_res_y", "1024");
        }
        else
        {
            ini = SetIniValue(ini, "untested", "reflection_quality", "default");
            ini = SetIniValue(ini, "untested", "water_quality", "default");
            ini = SetIniValue(ini, "untested", "water_lighting_quality", "default");
            ini = SetIniValue(ini, "untested", "water_simulation_quality", "default");
            ini = SetIniValue(ini, "untested", "water_surface_wave_sim_quality", "default");
            ini = SetIniValue(ini, "untested", "water_tessellation_quality", "default");
            ini = SetIniValue(ini, "untested", "water_reflection_ssr", "default");
            ini = SetIniValue(ini, "untested", "water_reflection_res_x", "default");
            ini = SetIniValue(ini, "untested", "water_reflection_res_y", "default");
        }

        var tmp = SettingsIni + ".new";
        File.WriteAllText(tmp, ini, utf8);
        File.Move(tmp, SettingsIni, overwrite: true);

        // 3. Update menu_style.ini (F10 opacity + console; remove legacy style/display_mode)
        var menu = ParseIni(MenuIni);
        menu["see"] = SelectedTag(MenuStyleBox);
        menu["console"] = SelectedTag(ConsoleBox);
        menu.Remove("style");
        menu.Remove("display_mode");
        var sb = new StringBuilder();
        foreach (var kv in menu.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append(kv.Key).Append(" = ").Append(kv.Value).Append('\n');
        File.WriteAllText(MenuIni, sb.ToString(), utf8);
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_running || _nrBusy || _updating) return;

        // Without the package's own scripts and larp.exe nothing can start: explain instead of failing silently.
        var missingFiles = GameSetup.MissingInstallFiles();
        if (missingFiles.Count > 0)
        {
            RefreshGameStatus();
            ShowInstallIncomplete(missingFiles);
            return;
        }

        // The game may have moved since the launcher opened: ask again instead of failing inside launch.ps1.
        if (!RefreshGameStatus() && !OpenGameSetup()) return;
        var game = GameSetup.Load();

        // FSR picked without AMD's files: offer the download instead of silently running the game's own upscaler.
        if (!await EnsureFsrBeforePlayAsync()) return;

        // DLSS 5 on without its model: ask for the DLSS 5 file; without one, play with DLSS 5 off.
        if (NeuralCheck.IsChecked == true && (!await EnsureNrFilesAsync() || !await EnsureNrModelAsync()))
        {
            NeuralCheck.IsChecked = false;
            StatusText.Text = "DLSS 5 Neural Rendering is off: its files or the DLSS 5 file are missing.";
        }

        try
        {
            SaveToDisk();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not save settings: " + ex.Message, "CNF-KittyGasm", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _running = true;
        _lastCrashExitCode = null;
        QuitButton.ToolTip = "Close the game";
        PlayButton.IsEnabled = false;
        UpdateButton.IsEnabled = false;
        BugButton.IsEnabled = false;
        AutoConfigButton.IsEnabled = false;
        PlayButton.Content = "Running GTA VI…";
        RefreshFsrNotice();
        RefreshNrControls();
        StatusText.Foreground = (Brush)FindResource("TextMuted");
        StatusText.Text = IsPipelineCacheCold(out var cachedPipelines)
            ? $"Game is running. Building the shader cache with all CPU cores ({cachedPipelines:N0} of ~{WarmPipelineCount:N0} pipelines) — the first runs stutter more."
            : "Game is running. Press F10 in-game for settings, Restart game, or Quit game.";

        var isSeriesS = SelectedTag(ConsoleBox) == "series-s";
        var keepIntro = SkipIntroCheck.IsChecked != true;
        var psArgs = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{LaunchPs1}\""
            + (isSeriesS ? " -SeriesS" : "")
            + (keepIntro ? " -Intro" : "")
            + (GameSetup.EnsureLaunchScriptSupportsGameExe() ? $" -GameExe \"{game.GameExe}\"" : "");

        int? crashCode = null;
        string? launchError = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = psArgs,
                WorkingDirectory = CnfRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                // launch.ps1 throws a readable message (bad options.ini line, game not found, ...) when it
                // cannot start the game; without this it went nowhere and Play looked like it did nothing.
                RedirectStandardError = true
            };

            _clockTick?.Pause(this);
            WindowState = WindowState.Minimized;

            var launchedAt = DateTime.Now.AddSeconds(-2);
            int exitCode = 0;
            Task<string>? stderrTask = null;
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                stderrTask = proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();
                exitCode = proc.ExitCode;
            }

            // If the user triggered F10 -> Restart, a newly spawned larp.exe may still be running.
            await Task.Delay(1200);
            while (Process.GetProcessesByName("larp").Length > 0)
            {
                await Task.Delay(1500);
            }

            // launch.ps1 writes logs\play.log only once larp.exe starts. A failure with no fresh play.log
            // means the game never started: show launch.ps1's own message, not a stale crash code.
            var gameStarted = File.Exists(PlayLog) && File.GetLastWriteTime(PlayLog) >= launchedAt;
            if (exitCode != 0 && !gameStarted)
            {
                string? stderr = null;
                if (stderrTask != null && await Task.WhenAny(stderrTask, Task.Delay(2000)) == stderrTask)
                {
                    stderr = stderrTask.Result;
                }
                launchError = FirstPowerShellError(stderr) ?? $"launch.ps1 stopped with exit code {exitCode}.";
            }
            else
            {
                var titleCode = BugReporter.TryReadTitleExitCode(PlayLog);
                if (titleCode is int c && c != 0)
                {
                    crashCode = c;
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Failed to launch CNF-KittyGasm: " + ex.Message, "CNF-KittyGasm", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            QuitButton.IsEnabled = true;
            _lastCrashExitCode = crashCode;
            PlayButton.Content = "▶   Play GTA VI";
            LoadFromDisk();
            UpdateButton.IsEnabled = !_updating;
            BugButton.IsEnabled = true;
            AutoConfigButton.IsEnabled = true;
            WindowState = WindowState.Normal;
            Activate();
            _clockTick?.Resume(this);
            if (launchError != null)
            {
                StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
                StatusText.Text = "The game did not start: " + launchError;
            }
            else if (crashCode is int code)
            {
                StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
                StatusText.Text = $"Game exited unexpectedly ({BugReporter.FormatExitCode(code)}) — click Bug to package redacted logs.";
            }
            else
            {
                StatusText.Foreground = (Brush)FindResource("TextMuted");
                StatusText.Text = "Game exited. Ready to launch again.";
            }
        }

        if (launchError != null)
        {
            MessageBox.Show(
                "The game did not start.\n\n" + launchError + "\n\n" +
                "Install folder: " + CnfRoot + "\n" +
                "Settings like the game folder, frame rate, resolution and stream budget live in options.ini there; " +
                "click the game status badge to pick the game folder again.",
                "CNF-KittyGasm — Could Not Start",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        else if (crashCode is int failedCode)
        {
            var ask = MessageBox.Show(
                $"GTA VI exited unexpectedly with code {BugReporter.FormatExitCode(failedCode)}.\n\n" +
                "Would you like to package redacted logs (larp zip-logs) and open a pre-filled GitHub bug report draft in your browser?\n\n" +
                "Nothing is uploaded automatically — you review everything before submitting.",
                "CNF-KittyGasm — Crash Helper",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (ask == MessageBoxResult.Yes)
            {
                await RunGuidedBugReportAsync(failedCode);
            }
        }
    }

    private void ApplyHardwareLabels(HardwareProfile hw)
    {
        var hasDlss = HardwareAdvisor.HasDlssDll(CnfRoot);
        var family = hw.UpscalerFamilyLabel(hasDlss);
        var prefix = (hw.Vendor == GpuVendor.Nvidia && hasDlss) ? "dlss" : "fsr";
        var nativeSuffix = (hw.Vendor == GpuVendor.Amd && hw.SupportsFsr4) ? "(100% + ML)" : "(100%)";

        var labels = new Dictionary<string, (string Tag, string Label)>
        {
            ["native"] = ($"{prefix}:native", $"{family} Native AA {nativeSuffix}"),
            ["ultra quality"] = ($"{prefix}:ultra quality", $"{family} Ultra Quality (77%)"),
            ["quality"] = ($"{prefix}:quality", $"{family} Quality (67%)"),
            ["balanced"] = ($"{prefix}:balanced", $"{family} Balanced (58%)"),
            ["performance"] = ($"{prefix}:performance", $"{family} Performance (50%)")
        };

        foreach (var item in UpscalerBox.Items.OfType<ComboBoxItem>())
        {
            var tag = item.Tag?.ToString() ?? "";
            var colon = tag.IndexOf(':');
            if (colon <= 0) continue;
            var engine = tag[..colon];
            if (engine is not ("fsr" or "dlss")) continue;
            var mode = tag[(colon + 1)..];
            if (labels.TryGetValue(mode, out var info))
            {
                item.Tag = info.Tag;
                item.Content = info.Label;
            }
        }

        AutoConfigButton.ToolTip = "Click to auto-configure for your PC:\n\n" + hw.SummaryBlock();
    }

    private void AutoConfigButton_Click(object sender, RoutedEventArgs e)
    {
        if (_running || _updating) return;
        _hardware = HardwareAdvisor.Detect();
        ApplyHardwareLabels(_hardware);
        PromptAutoConfigure(isFirstRun: false);
    }

    private void PromptAutoConfigure(bool isFirstRun)
    {
        var hw = _hardware ?? HardwareAdvisor.Detect();
        var preset = HardwareAdvisor.Recommend(hw, HardwareAdvisor.HasDlssDll(CnfRoot));

        var intro = isFirstRun
            ? "First-time setup detected! CNF-KittyGasm scanned your PC hardware and monitor:"
            : "Detected PC hardware and monitor:";
        var unsupportedGpu = HardwareAdvisor.UnsupportedGpuReason(hw.Vendor, hw.GpuName);
        if (unsupportedGpu != null)
            intro = $"⚠ {hw.GpuName} is not supported by CNF-KittyGasm (it needs a DirectX 12 Ultimate GPU) — see the first note below.\n\n" + intro;

        var msg =
            $"{intro}\n\n" +
            hw.SummaryBlock() + "\n\n" +
            "Recommended Settings:\n" +
            preset.SummaryBlock() + "\n\n" +
            "Apply and save these settings now?";

        var answer = MessageBox.Show(
            msg,
            "CNF-KittyGasm — Hardware Auto-Configure",
            MessageBoxButton.YesNo,
            unsupportedGpu != null ? MessageBoxImage.Warning : MessageBoxImage.Information);

        if (answer != MessageBoxResult.Yes) return;

        _loading = true;
        try
        {
            SelectTag(ConsoleBox, preset.ConsoleProfile, "series-x");
            SelectTag(DisplayModeBox, preset.DisplayMode, "borderless");
            SelectTag(ResolutionBox, preset.Resolution, "2560x1440");
            SelectTag(FrameRateBox, preset.FrameRate, "30");
            SelectTag(UpscalerBox, preset.UpscalerTag, "fsr:quality");
            SelectTag(FrameGenBox, preset.FrameGenTag, "off");
            SelectTag(WaterPresetBox, preset.WaterPreset, "default");
            SelectTag(StreamingBox, preset.StreamingPreset, "auto");
            SelectTag(AntiLagBox, preset.AntiLagTag, "0");
            SharpTexCheck.IsChecked = preset.SharpTextures;
            MotionBlurCheck.IsChecked = preset.MotionBlur;
            SkipIntroCheck.IsChecked = preset.SkipIntro;
            HwRtCheck.IsChecked = _hardware == null || _hardware.VramGiB > 8.5;
            UpdateFrameGenEnabled();
        }
        finally
        {
            _loading = false;
        }

        try
        {
            SaveToDisk();
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = $"Auto-configured for {hw.ShortGpuLabel()} ({preset.Resolution}, {preset.UpscalerFriendly}, {preset.FrameRate} FPS).";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not save auto-configured settings: " + ex.Message, "CNF-KittyGasm", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RunHardwareSelfTest(string outPath)
    {
        var sb = new StringBuilder();
        var hw = _hardware ?? HardwareAdvisor.Detect();
        var livePreset = HardwareAdvisor.Recommend(hw, HardwareAdvisor.HasDlssDll(CnfRoot));
        sb.AppendLine("=== LIVE MACHINE ===");
        sb.AppendLine(hw.SummaryBlock());
        sb.AppendLine($"Tier={hw.Tier} SupportsFsr4={hw.SupportsFsr4} Hybrid={hw.HasHybridGraphics}");
        sb.AppendLine("--- Live Preset ---");
        sb.AppendLine(livePreset.SummaryBlock());

        // Synthetic matrix verification
        var cases = new (string Label, HardwareProfile Profile, bool HasDlss)[]
        {
            ("Wife PC: i5-13600K + RX 6900 XT (16GB) @ 1440p 144Hz", new HardwareProfile
            {
                CpuName = "13th Gen Intel(R) Core(TM) i5-13600K", PhysicalCores = 14, LogicalCores = 20, PCores = 6, ECores = 8,
                RamGiB = 32, GpuName = "AMD Radeon RX 6900 XT", Vendor = GpuVendor.Amd, VramGiB = 16,
                SupportsFsr4 = HardwareAdvisor.AmdRunsFsr4(GpuVendor.Amd, "AMD Radeon RX 6900 XT"),
                Tier = HardwareAdvisor.ClassifyGpuTier(GpuVendor.Amd, "AMD Radeon RX 6900 XT", 16),
                DisplayWidth = 2560, DisplayHeight = 1440, DisplayRefreshHz = 144, DisplayScalePercent = 100
            }, false),
            ("4K TV + RX 6900 XT (16GB) @ 4K 60Hz (150% DPI)", new HardwareProfile
            {
                CpuName = "13th Gen Intel(R) Core(TM) i5-13600K", PhysicalCores = 14, LogicalCores = 20, PCores = 6, ECores = 8,
                RamGiB = 32, GpuName = "AMD Radeon RX 6900 XT", Vendor = GpuVendor.Amd, VramGiB = 16,
                SupportsFsr4 = HardwareAdvisor.AmdRunsFsr4(GpuVendor.Amd, "AMD Radeon RX 6900 XT"),
                Tier = HardwareAdvisor.ClassifyGpuTier(GpuVendor.Amd, "AMD Radeon RX 6900 XT", 16),
                DisplayWidth = 3840, DisplayHeight = 2160, DisplayRefreshHz = 60, DisplayScalePercent = 150
            }, false),
            ("4K Monitor + RTX 4060 (8GB) + 6-core CPU @ 4K 60Hz", new HardwareProfile
            {
                CpuName = "Intel(R) Core(TM) i5-12400F", PhysicalCores = 6, LogicalCores = 8,
                RamGiB = 16, GpuName = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia, VramGiB = 8,
                SupportsFsr4 = false, Tier = HardwareAdvisor.ClassifyGpuTier(GpuVendor.Nvidia, "NVIDIA GeForce RTX 4060", 8),
                DisplayWidth = 3840, DisplayHeight = 2160, DisplayRefreshHz = 60, DisplayScalePercent = 150
            }, false),
            ("Ultrawide 3440x1440 + RX 9070 XT (16GB) @ 165Hz", new HardwareProfile
            {
                CpuName = "Intel(R) Core(TM) Ultra 7 270K Plus", PhysicalCores = 24, LogicalCores = 24, PCores = 8, ECores = 16,
                RamGiB = 32, GpuName = "AMD Radeon RX 9070 XT", Vendor = GpuVendor.Amd, VramGiB = 16,
                SupportsFsr4 = HardwareAdvisor.AmdRunsFsr4(GpuVendor.Amd, "AMD Radeon RX 9070 XT"),
                Tier = HardwareAdvisor.ClassifyGpuTier(GpuVendor.Amd, "AMD Radeon RX 9070 XT", 16),
                DisplayWidth = 3440, DisplayHeight = 1440, DisplayRefreshHz = 165, DisplayScalePercent = 100
            }, false),
            Profile("GTX 1080 Ti (11GB) + Ryzen 7 5800X @ 1440p 144Hz (unsupported)", "AMD Ryzen 7 5800X 8-Core Processor", 8, 16, 32, "NVIDIA GeForce GTX 1080 Ti", GpuVendor.Nvidia, 11, 2560, 1440, 144),
            Profile("GTX 1660 Super (6GB) @ 1080p 60Hz (unsupported)", "Intel(R) Core(TM) i5-10400F", 6, 12, 16, "NVIDIA GeForce GTX 1660 SUPER", GpuVendor.Nvidia, 6, 1920, 1080, 60),
            Profile("RX 5700 XT (8GB) + Ryzen 5 3600 @ 1440p (unsupported)", "AMD Ryzen 5 3600 6-Core Processor", 6, 12, 16, "AMD Radeon RX 5700 XT", GpuVendor.Amd, 8, 2560, 1440, 144),
            Profile("RX 580 (8GB) @ 1080p (unsupported)", "AMD Ryzen 5 2600", 6, 12, 16, "Radeon RX 580 Series", GpuVendor.Amd, 8, 1920, 1080, 60),
            Profile("Laptop Iris Xe only @ 1080p (unsupported)", "11th Gen Intel(R) Core(TM) i7-1165G7", 4, 8, 16, "Intel(R) Iris(R) Xe Graphics", GpuVendor.Intel, 0, 1920, 1080, 60),
            Profile("RTX 2070 Super (8GB) + Ryzen 7 3700X @ 1440p", "AMD Ryzen 7 3700X 8-Core Processor", 8, 16, 32, "NVIDIA GeForce RTX 2070 SUPER", GpuVendor.Nvidia, 8, 2560, 1440, 144),
            Profile("RTX 2080 Ti (11GB) + i7-9700K @ 1440p", "Intel(R) Core(TM) i7-9700K", 8, 8, 32, "NVIDIA GeForce RTX 2080 Ti", GpuVendor.Nvidia, 11, 2560, 1440, 144),
            Profile("RTX 3050 (8GB) + i5-12400F @ 1080p", "12th Gen Intel(R) Core(TM) i5-12400F", 6, 12, 16, "NVIDIA GeForce RTX 3050", GpuVendor.Nvidia, 8, 1920, 1080, 144),
            Profile("Arc B580 (12GB) + i5-13400F @ 1440p", "13th Gen Intel(R) Core(TM) i5-13400F", 10, 16, 32, "Intel(R) Arc(TM) B580 Graphics", GpuVendor.Intel, 12, 2560, 1440, 144),
            Profile("RX 7800 XT (16GB) + Ryzen 7 7800X3D @ 1440p 165Hz", "AMD Ryzen 7 7800X3D 8-Core Processor", 8, 16, 32, "AMD Radeon RX 7800 XT", GpuVendor.Amd, 16, 2560, 1440, 165),
        };

        static (string, HardwareProfile, bool) Profile(string label, string cpu, int cores, int threads, int ramGiB, string gpu, GpuVendor vendor, double vramGiB, int w, int h, int hz) =>
            (label, new HardwareProfile
            {
                CpuName = cpu, PhysicalCores = cores, LogicalCores = threads, RamGiB = ramGiB,
                GpuName = gpu, Vendor = vendor, VramGiB = vramGiB,
                SupportsFsr4 = HardwareAdvisor.AmdRunsFsr4(vendor, gpu),
                Tier = HardwareAdvisor.ClassifyGpuTier(vendor, gpu, vramGiB),
                DisplayWidth = w, DisplayHeight = h, DisplayRefreshHz = hz, DisplayScalePercent = 100
            }, false);

        foreach (var (label, prof, dlss) in cases)
        {
            var p = HardwareAdvisor.Recommend(prof, dlss);
            sb.AppendLine();
            sb.AppendLine($"=== {label} ===");
            sb.AppendLine($"console={p.ConsoleProfile} res={p.Resolution} disp={p.DisplayMode} up={p.UpscalerTag} ({p.UpscalerFriendly}) fps={p.FrameRate} water={p.WaterPreset} stream={p.StreamingPreset}");
            foreach (var n in p.Notes) sb.AppendLine("  note: " + n);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, sb.ToString());
    }

    private async void BugButton_Click(object sender, RoutedEventArgs e)
    {
        if (_running || _updating) return;

        var confirm = MessageBox.Show(
            "Prepare a GitHub bug report?\n\n" +
            "This will:\n" +
            "1. Run 'larp.exe zip-logs' to create a path-redacted log archive.\n" +
            "2. Open File Explorer with that .zip highlighted so you can inspect it.\n" +
            "3. Open a pre-filled GitHub issue draft in your browser.\n\n" +
            "Nothing is sent automatically — you review and submit it yourself.",
            "CNF-KittyGasm — Report Bug",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (confirm != MessageBoxResult.Yes) return;

        await RunGuidedBugReportAsync(_lastCrashExitCode);
    }

    private async Task RunGuidedBugReportAsync(int? exitCode)
    {
        BugButton.IsEnabled = false;
        var prevText = StatusText.Text;
        try
        {
            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
            StatusText.Text = "Packaging redacted logs with larp.exe zip-logs…";

            var ctx = new BugReportContext(
                CnfRoot: CnfRoot,
                BuildVersion: Updater.FormatVersion(Updater.GetInstalledVersion(BuildTxt)),
                ConsoleProfile: SelectedTag(ConsoleBox),
                Resolution: SelectedTag(ResolutionBox),
                Upscaler: SelectedTag(UpscalerBox),
                FrameGen: SelectedTag(FrameGenBox),
                ExitCode: exitCode);

            var result = await BugReporter.PrepareReportAsync(ctx);
            BugReporter.OpenReportInBrowserAndExplorer(result);

            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = result.ZipPath != null
                ? $"✓ Draft opened in browser — drag {Path.GetFileName(result.ZipPath)} into the issue."
                : "✓ Bug report draft opened in browser.";
        }
        catch (Exception ex)
        {
            StatusText.Foreground = (Brush)FindResource("TextMuted");
            StatusText.Text = prevText;
            MessageBox.Show("Could not prepare bug report: " + ex.Message, "CNF-KittyGasm", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BugButton.IsEnabled = !_running;
        }
    }

    private bool _clearingCache;

    /// <summary>
    /// Troubleshooting: removes the whole translated-shader cache after saying its size and what clearing costs.
    /// Refused while the game runs. Old builds' translations need no button: larp removes them itself.
    /// </summary>
    private async void ClearCacheButton_Click(object sender, RoutedEventArgs e)
    {
        if (_clearingCache || _updating) return;
        if (_running || ShaderCache.GameRunning())
        {
            MessageBox.Show("Close the game first: the shader cache is in use while it runs.",
                "CNF-KittyGasm — Shader cache", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dir = ShaderCache.Dir(CnfRoot);
        _clearingCache = true;
        ClearCacheButton.IsEnabled = false;
        StatusText.Foreground = (Brush)FindResource("TextMuted");
        StatusText.Text = "Measuring the shader cache…";
        try
        {
            var (files, bytes) = await Task.Run(() => ShaderCache.Measure(dir));
            if (files == 0)
            {
                StatusText.Text = "The shader cache is empty.";
                return;
            }
            var answer = MessageBox.Show(
                $"The shader cache holds {files:N0} files ({ShaderCache.Size(bytes)}).\n\n" +
                "Clearing it is for troubleshooting, e.g. graphics glitches or crashes that started after a driver update. " +
                "Translations from older versions are already removed automatically a few minutes into each session.\n\n" +
                "The next start translates every shader again: about 8 minutes at the menu, using every CPU core.\n\n" +
                "Clear the shader cache now?",
                "CNF-KittyGasm — Shader cache", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                StatusText.Text = $"Shader cache kept ({files:N0} files, {ShaderCache.Size(bytes)}).";
                return;
            }
            PlayButton.IsEnabled = false;
            var progress = new Progress<long>(n => StatusText.Text = $"Clearing the shader cache… {n:N0} of {files:N0} files");
            var (removed, freed) = await Task.Run(() => ShaderCache.Clear(dir, progress));
            StatusText.Foreground = (Brush)FindResource("AccentGreen");
            StatusText.Text = removed >= files
                ? $"✓ Shader cache cleared ({ShaderCache.Size(freed)} freed). The next start rebuilds shaders (about 8 minutes)."
                : $"✓ Shader cache cleared: {removed:N0} of {files:N0} files ({ShaderCache.Size(freed)}); the rest were in use.";
        }
        catch (Exception ex)
        {
            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FB7185"));
            StatusText.Text = "✕ Could not clear the shader cache: " + ex.Message.Split('\n')[0];
        }
        finally
        {
            _clearingCache = false;
            ClearCacheButton.IsEnabled = true;
            if (!_running) RefreshGameStatus();
        }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var target = File.Exists(PlayLog) ? PlayLog : Path.Combine(CnfRoot, "logs");
        if (File.Exists(target) || Directory.Exists(target))
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(SettingsIni))
            Process.Start(new ProcessStartInfo(SettingsIni) { UseShellExecute = true });
    }

    private void UpdateBadge_Click(object sender, MouseButtonEventArgs e) => UpdateButton_Click(sender, new RoutedEventArgs());

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _running) return;

        if (_availableUpdate != null)
        {
            await PromptAndInstallUpdateAsync(_availableUpdate);
            return;
        }

        var result = await CheckForUpdatesAsync(silent: false);
        if (result?.UpdateAvailable == true && result.Latest != null)
        {
            await PromptAndInstallUpdateAsync(result.Latest);
        }
    }

    private async Task<UpdateCheckResult?> CheckForUpdatesAsync(bool silent)
    {
        if (_updating) return null;
        _updating = true;
        try
        {
            UpdateButton.IsEnabled = false;
            if (!silent)
            {
                UpdateButton.Content = "…";
                StatusText.Foreground = (Brush)FindResource("TextMuted");
                StatusText.Text = "Checking GitHub for the latest CNF-KittyGasm release…";
            }

            var result = await Updater.CheckLatestReleaseAsync(BuildTxt);
            if (result.Error != null)
            {
                _availableUpdate = null;
                UpdateBadge.Visibility = Visibility.Collapsed;
                UpdateButton.Style = (Style)FindResource("SecondaryButton");
                UpdateButton.Content = "↻";
                UpdateButton.ToolTip = $"Last check failed ({result.Error}). Click to retry.";
                if (!silent)
                {
                    StatusText.Foreground = (Brush)FindResource("TextMuted");
                    StatusText.Text = "Could not check GitHub for updates: " + result.Error;
                }
                return result;
            }

            if (result.UpdateAvailable && result.Latest != null)
            {
                _availableUpdate = result.Latest;
                var latestVer = Updater.FormatVersion(result.Latest.ParsedVersion);
                var currentVer = Updater.FormatVersion(result.CurrentVersion);
                UpdateBadgeText.Text = $"★ {latestVer}";
                UpdateBadge.Visibility = Visibility.Visible;
                UpdateButton.Style = (Style)FindResource("UpdateAlertButton");
                UpdateButton.Content = $"⬇ {latestVer}";
                UpdateButton.ToolTip = $"Update available: {latestVer} (installed: {currentVer}). Click to download and install.";
                StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
                StatusText.Text = $"★ Update available: {latestVer} (installed: {currentVer}) — click ⬇ {latestVer} to update.";
            }
            else
            {
                _availableUpdate = null;
                var currentVer = Updater.FormatVersion(result.CurrentVersion);
                UpdateBadge.Visibility = Visibility.Collapsed;
                UpdateButton.Style = (Style)FindResource("SecondaryButton");
                UpdateButton.Content = "↻";
                UpdateButton.ToolTip = $"Up to date ({currentVer}). Click to check GitHub again.";
                if (!silent)
                {
                    StatusText.Foreground = (Brush)FindResource("AccentGreen");
                    StatusText.Text = $"✓ CNF-KittyGasm {currentVer} is up to date.";
                }
            }

            return result;
        }
        finally
        {
            _updating = false;
            UpdateButton.IsEnabled = !_running;
        }
    }

    private async Task PromptAndInstallUpdateAsync(ReleaseInfo release)
    {
        if (Process.GetProcessesByName("larp").Length > 0 ||
            Process.GetProcessesByName("game_scarlett_master").Length > 0)
        {
            MessageBox.Show(
                "Please close GTA VI / larp.exe before installing the update.",
                "CNF-KittyGasm Updater",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var currentVer = Updater.FormatVersion(Updater.GetInstalledVersion(BuildTxt));
        var targetVer = Updater.FormatVersion(release.ParsedVersion);

        if (release.UpdateZip == null && release.LarpExe == null && release.LauncherExe == null)
        {
            var open = MessageBox.Show(
                $"CNF-KittyGasm {targetVer} is available on GitHub (installed: {currentVer}), but no automatic download package was attached.\n\nOpen the release page in your browser?",
                "CNF-KittyGasm Updater",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true });
            }
            return;
        }

        var sizeNote = release.UpdateZip is { Size: > 0 } z
            ? $" ({z.Size / (1024.0 * 1024.0):0.0} MB)"
            : "";

        var confirm = MessageBox.Show(
            $"Update CNF-KittyGasm from {currentVer} to {targetVer}{sizeNote}?\n\n" +
            "Your game files, saves, settings, and shader cache will not be modified. " +
            "The launcher will download, verify, apply the update, and restart automatically.",
            "CNF-KittyGasm Updater",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        _updating = true;
        PlayButton.IsEnabled = false;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "…";

        try
        {
            var progress = new Progress<string>(msg =>
            {
                StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FDE047"));
                StatusText.Text = msg;
            });

            await Updater.DownloadAndStageUpdateAsync(release, CnfRoot, progress);
            Close();
        }
        catch (Exception ex)
        {
            _updating = false;
            PlayButton.IsEnabled = !_running;
            UpdateButton.IsEnabled = true;
            UpdateButton.Content = $"⬇ {targetVer}";
            StatusText.Foreground = (Brush)FindResource("TextMuted");
            StatusText.Text = "Update failed: " + ex.Message;

            var open = MessageBox.Show(
                $"Automatic update failed:\n{ex.Message}\n\nOpen the GitHub release page to download manually?",
                "CNF-KittyGasm Updater",
                MessageBoxButton.YesNo,
                MessageBoxImage.Error);
            if (open == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true });
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowFailedUpdate()
    {
        var marker = Path.Combine(CnfRoot, "logs", "update-failed.txt");
        if (!File.Exists(marker)) return;
        try
        {
            var parts = File.ReadAllText(marker).Trim().Split('|', 2);
            File.Delete(marker);
            var reason = parts.Length > 1 ? parts[1] : "unknown";
            MessageBox.Show(
                $"The update to {parts[0]} did not finish:\n{reason}\n\nClose the game if it is running and press Update again. Details are in logs\\update.log.",
                "CNF-KittyGasm Updater", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The bottom ✕: closes this install's game, whichever launcher started it; never the launcher (the top ✕ does
    /// that). The game is asked to close as its window's ✕ would; one still running 20 s later is ended.
    /// </summary>
    private async void QuitButton_Click(object sender, RoutedEventArgs e)
    {
        var running = GameProcesses();
        if (running.Count == 0)
        {
            StatusText.Foreground = (Brush)FindResource("TextMuted");
            StatusText.Text = "The game isn't running.";
            return;
        }
        foreach (var p in running) p.Dispose();
        var answer = MessageBox.Show(this, "Close GTA VI? Progress since the last save is lost.",
            "CNF-KittyGasm", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        QuitButton.IsEnabled = false;
        StatusText.Foreground = (Brush)FindResource("TextMuted");
        StatusText.Text = "Closing the game…";
        var games = GameProcesses();
        foreach (var p in games)
        {
            try { p.CloseMainWindow(); } catch { }
        }
        var until = DateTime.Now.AddSeconds(20);
        while (DateTime.Now < until && games.Any(p => { try { return !p.HasExited; } catch { return false; } }))
            await Task.Delay(500);
        foreach (var p in games)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            p.Dispose();
        }
        // A game another launcher started: nothing here waits on it, so the button and status come back now.
        if (!_running)
        {
            QuitButton.IsEnabled = true;
            StatusText.Text = "Game closed.";
        }
    }

    /// <summary>The running larp.exe processes of this install (bin\larp.exe here, not another copy's).</summary>
    private List<Process> GameProcesses()
    {
        var ours = Path.GetFullPath(Path.Combine(CnfRoot, "bin", "larp.exe"));
        var found = new List<Process>();
        foreach (var p in Process.GetProcessesByName("larp"))
        {
            string? path = null;
            try { path = p.MainModule?.FileName; } catch { }
            if (path != null && string.Equals(Path.GetFullPath(path), ours, StringComparison.OrdinalIgnoreCase)) found.Add(p);
            else p.Dispose();
        }
        return found;
    }

    // --- Helpers ---

    private static string InferStreamingTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";
        if (!int.TryParse(raw.Trim(), out var n)) return "auto";
        if (n <= 2) return "low";
        var half = Math.Clamp(Environment.ProcessorCount / 2, 4, 12);
        var auto = Math.Clamp(Environment.ProcessorCount / 4, 2, 8);
        if (n == auto) return "auto";
        return n <= half ? "high" : "max";
    }

    private static (string workers, string priority) ResolveStreamingPreset(string tag)
    {
        var cpus = Environment.ProcessorCount;
        return tag switch
        {
            "low" => ("2", "-1"),
            "high" => (Math.Clamp(cpus / 2, 4, 12).ToString(), "-1"),
            "max" => (Math.Max(2, cpus - 2).ToString(), "0"),
            _ => ("auto", "-1"),
        };
    }

    private static string SelectedTag(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private static void SelectTag(ComboBox box, string value, string fallback)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, fallback, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static string Get(Dictionary<string, string> map, string key, string fallback) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    private static Dictionary<string, string> ParseIni(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;
        foreach (var raw in File.ReadAllLines(path))
        {
            var t = raw.Trim();
            if (t.Length == 0 || t[0] is ';' or '#' or '[') continue;
            var eq = t.IndexOf('=');
            if (eq <= 0) continue;
            var val = t[(eq + 1)..].Split(';', '#')[0].Trim();
            map[t[..eq].Trim()] = val;
        }
        return map;
    }

    private static string SetIniValue(string text, string section, string key, string value)
    {
        var nl = text.Contains("\r\n", StringComparison.Ordinal) || text.Length == 0 ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var line = $"{key} = {value}";
        for (int i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (t.Length == 0 || t[0] is ';' or '#' or '[') continue;
            var eq = t.IndexOf('=');
            if (eq > 0 && string.Equals(t[..eq].Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = line;
                return string.Join(nl, lines);
            }
        }
        var header = "[" + section + "]";
        var h = lines.FindIndex(l => string.Equals(l.Trim(), header, StringComparison.OrdinalIgnoreCase));
        if (h < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0) lines.Add("");
            lines.Add(header);
            lines.Add(line);
        }
        else
        {
            var next = h + 1;
            while (next < lines.Count && !lines[next].Trim().StartsWith('[')) next++;
            var at = next;
            while (at > h + 1 && lines[at - 1].Trim().Length == 0) at--;
            lines.Insert(at, line);
        }
        return string.Join(nl, lines);
    }

    private static string? ReadPsEnv(string text, string varName)
    {
        var m = Regex.Match(text, $@"^\s*\$env:{Regex.Escape(varName)}\s*=\s*['""]([^'""]*)['""]", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string SetPsEnv(string text, string varName, string value)
    {
        var pattern = $@"^(\s*\$env:{Regex.Escape(varName)}\s*=\s*)['""][^'""]*['""]";
        if (Regex.IsMatch(text, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            return Regex.Replace(text, pattern, $"$1'{value}'", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        const string anchor = "$env:LARP_FSR_PATH = Join-Path $bin 'fsr'";
        if (text.Contains(anchor, StringComparison.Ordinal))
        {
            return text.Replace(anchor, anchor + nl + $"$env:{varName} = '{value}'");
        }
        return text + nl + $"$env:{varName} = '{value}'";
    }
}
