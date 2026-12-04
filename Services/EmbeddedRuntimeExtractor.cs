using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.Web.WebView2.Core;

namespace MultiViewStudio.Services;

public static class EmbeddedRuntimeExtractor
{
    private const string EmbeddedCabResourceName = "MultiViewStudio.NativeLibs.WebView2FixedRuntime.cab";
    private const string MarkerFileName = ".extracted_ok_v1";

    public static string AppDataRoot
    {
        get
        {
            // Portable mode: use folder beside actual EXE (Environment.ProcessPath) if writable, else LocalAppData
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            var portableDir = Path.Combine(exeDir, "MultiViewStudio_Data");
            try
            {
                Directory.CreateDirectory(portableDir);
                var probe = Path.Combine(portableDir, ".write_test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return portableDir;
            }
            catch
            {
                var local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MultiViewStudio");
                Directory.CreateDirectory(local);
                return local;
            }
        }
    }

    public static string WebView2RuntimeDir => Path.Combine(AppDataRoot, "WebView2Runtime");

    // Isolate browser session profile strictly under OS LocalAppData so copying the portable EXE folder never leaks login sessions
    public static string WebView2UserDataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MultiViewStudio",
                "WebView2Profile");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string BundledCabPath => Path.Combine(AppContext.BaseDirectory, "WebView2FixedRuntime.cab");

    public static bool HasEmbeddedWebView2Cab()
    {
        if (File.Exists(BundledCabPath) && new FileInfo(BundledCabPath).Length > 50 * 1024 * 1024)
            return true;
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceInfo(EmbeddedCabResourceName) != null;
    }

    public static bool IsSystemWebView2Available()
    {
        try
        {
            var ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return !string.IsNullOrWhiteSpace(ver);
        }
        catch
        {
            return false;
        }
    }

    public static string? GetExtractedWebView2ExecutableFolder()
    {
        var marker = Path.Combine(WebView2RuntimeDir, MarkerFileName);
        if (!File.Exists(marker)) return null;

        if (File.Exists(Path.Combine(WebView2RuntimeDir, "msedgewebview2.exe")))
            return WebView2RuntimeDir;

        var sub = Directory.GetDirectories(WebView2RuntimeDir)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "msedgewebview2.exe")));
        return sub;
    }

    public static bool NeedsWebView2Extraction(bool preferEmbedded)
    {
        if (!HasEmbeddedWebView2Cab()) return false;
        if (GetExtractedWebView2ExecutableFolder() != null) return false;
        if (!preferEmbedded && IsSystemWebView2Available()) return false;
        return true;
    }

    public static async Task<string?> EnsureWebView2RuntimeAsync(bool preferEmbedded, Action<string>? onProgress = null)
    {
        var existing = GetExtractedWebView2ExecutableFolder();
        if (existing != null)
            return existing;

        if (!preferEmbedded && IsSystemWebView2Available())
            return null; // null means use system Evergreen WebView2

        if (!HasEmbeddedWebView2Cab())
            return null;

        return await Task.Run(() =>
        {
            try
            {
                onProgress?.Invoke("완전 독립 WebView2 브라우저 엔진을 준비 중입니다 (최초 1회)...");
                Directory.CreateDirectory(WebView2RuntimeDir);

                string cabSourcePath;
                bool deleteTempCab = false;
                if (File.Exists(BundledCabPath) && new FileInfo(BundledCabPath).Length > 50 * 1024 * 1024)
                {
                    cabSourcePath = BundledCabPath;
                }
                else
                {
                    cabSourcePath = Path.Combine(Path.GetTempPath(), $"mv_wv2_{Guid.NewGuid():N}.cab");
                    deleteTempCab = true;
                    using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedCabResourceName);
                    if (stream == null) return null;
                    using var fs = File.Create(cabSourcePath);
                    stream.CopyTo(fs);
                }

                try
                {
                    onProgress?.Invoke("WebView2 독립 런타임 압축 해제 중... (최초 1회 약 10~25초)");
                    var psi = new ProcessStartInfo
                    {
                        FileName = "expand.exe",
                        Arguments = $"\"{cabSourcePath}\" -F:* \"{WebView2RuntimeDir}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        int extractedCount = 0;
                        proc.OutputDataReceived += (_, args) =>
                        {
                            if (!string.IsNullOrEmpty(args.Data))
                            {
                                extractedCount++;
                                if (extractedCount % 25 == 0)
                                    onProgress?.Invoke($"WebView2 독립 런타임 압축 해제 중... ({extractedCount}개 처리됨)");
                            }
                        };
                        proc.ErrorDataReceived += (_, _) => { };
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                        proc.WaitForExit();
                    }

                    // Check nested or flat folder
                    var nested = Directory.GetDirectories(WebView2RuntimeDir)
                        .FirstOrDefault(d => File.Exists(Path.Combine(d, "msedgewebview2.exe")));

                    if (nested != null || File.Exists(Path.Combine(WebView2RuntimeDir, "msedgewebview2.exe")))
                    {
                        File.WriteAllText(Path.Combine(WebView2RuntimeDir, MarkerFileName), DateTime.UtcNow.ToString("O"));
                        onProgress?.Invoke("WebView2 독립 런타임 준비 완료!");
                        return nested ?? WebView2RuntimeDir;
                    }
                }
                finally
                {
                    if (deleteTempCab)
                    {
                        try { if (File.Exists(cabSourcePath)) File.Delete(cabSourcePath); } catch { }
                    }
                }
            }
            catch
            {
                // Fallback to system WebView2 if extraction fails
            }
            return null;
        });
    }
}
