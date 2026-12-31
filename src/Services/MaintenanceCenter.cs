using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace UltimateControlCenter.Services;

internal static class MaintenanceCenter
{
    internal static event Action? RestartRequested;

    internal static IResult InstallerResponse(HttpResponse response, object result)
    {
        if (JsonSerializer.SerializeToElement(result).TryGetProperty("restarting", out var restarting)
            && restarting.ValueKind == JsonValueKind.True)
        {
            response.OnCompleted(() =>
            {
                RestartRequested?.Invoke();
                return Task.CompletedTask;
            });
        }
        return Results.Json(result);
    }

    internal static string SafeFlag(string root) => Path.Combine(root, "ControlCenter", "safe-next-start.flag");
    internal static bool IsSafeLaunch(string[] args, string root) =>
        args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase)) || File.Exists(SafeFlag(root));

    internal static void ScheduleSafeStart(string root, bool enabled)
    {
        string flag = SafeFlag(root);
        if (!enabled) { File.Delete(flag); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(flag)!);
        AtomicJsonStore.WriteText(flag, JsonSerializer.Serialize(new { requestedAt = DateTime.UtcNow }), writeShaSidecar: false);
    }

    internal static string? BeforeChange(string? route) => route?.TrimEnd('/').ToLowerInvariant() switch
    {
        "/api/gpu/profile" or "/api/display/full/gpu-color" => "GPU settings",
        "/api/display/full/mode" or "/api/display/full/dpi" or "/api/display/full/icc"
            or "/api/display/full/vrr" or "/api/tv/settings" => "Display settings",
        "/api/system-control/rtss-vrr/sync" or "/api/system-control/rtss-vrr/configure" => "Frame rate policy",
        "/api/devices/input/apply" => "Input settings",
        "/api/system-control/companions/verify-repair" => "Companion repair",
        "/api/ecosystem/updater/apply" => "App update",
        "/api/ecosystem/updater/rollback" => "App rollback",
        "/api/ecosystem/updater/config" => "Update preferences",
        _ => null
    };

    internal static async Task CaptureBeforeChange(HttpContext context, Func<Task> next)
    {
        if (HttpMethods.IsPost(context.Request.Method) && BeforeChange(context.Request.Path.Value) is string action)
        {
            try
            {
                var saved = SystemControlPlaneService.SaveSnapshot("Before " + action, "automatic");
                if (saved["ok"] is not true) throw new IOException("Incomplete backup.");
            }
            catch (Exception)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(new { ok = false,
                    message = "Could not back up UCC settings. Check free space and write permissions before retrying." });
                return;
            }
        }
        await next();
    }

    internal static List<string> InvalidSettings()
    {
        var faults = new List<string>();
        foreach (var e in SystemControlPlaneService.KnownConfigs)
        {
            string path = SystemControlPlaneService.ResolveConfigDiskPath(e);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.ValueKind.ToString().Equals(e.RootKind, StringComparison.OrdinalIgnoreCase))
                    faults.Add(e.FileName);
            }
            catch (Exception) { faults.Add(e.FileName); }
        }
        return faults;
    }

    internal static object LocalHealth(string app, string root)
    {
        var missing = new[] { "wwwroot/index.html", "wwwroot/ucc-edition.txt", "Assets/app.ico",
            "scripts/Apply-UccSelfUpdate.ps1" }.Where(f => !File.Exists(Path.Combine(app, f))).ToArray();
        return new { ok = true, version = AppVersionInfo.DisplayVersion, safeNext = File.Exists(SafeFlag(root)),
            checkedAt = DateTimeOffset.UtcNow, missing, invalid = InvalidSettings() };
    }

    internal static void MapMaintenance(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/maintenance/health", () =>
            Results.Json(LocalHealth(AppContext.BaseDirectory, ProcessRunner.GameToolsDir)));
        app.MapGet("/api/maintenance/dependencies", (SystemControlPlaneService svc) =>
            Results.Json(svc.BuildCompanionDependencyMatrix(forceRefresh: true)));
        app.MapPost("/api/maintenance/safe-start", (JsonElement body) =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("enabled", out var enabled)
                || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Results.BadRequest(new { ok = false, message = "Choose whether to use Safe Mode." });
            ScheduleSafeStart(ProcessRunner.GameToolsDir, enabled.GetBoolean());
            return Results.Json(new { ok = true, safeNext = enabled.GetBoolean() });
        });
    }

    // Runs before Kestrel, WebView2, optional downloads, hardware watchers and network integrations.
    internal static void RunRecovery(bool headless)
    {
        if (headless)
        {
            Console.WriteLine("SAFE_MODE_READY");
            Console.Out.Flush();
            return;
        }
        ScheduleSafeStart(ProcessRunner.GameToolsDir, false);
        ApplicationConfiguration.Initialize();
        using var form = new Form
        {
            Text = $"UCC · Safe Mode · {AppVersionInfo.DisplayVersion}", ClientSize = new Size(630, 400),
            MinimumSize = new Size(580, 390), StartPosition = FormStartPosition.CenterScreen,
            BackColor = Color.FromArgb(21, 28, 38), ForeColor = Color.White, Font = new Font("Segoe UI", 10)
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 6 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(i == 3 ? SizeType.Percent : SizeType.AutoSize, 100));
        form.Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Safe Mode", Font = new Font("Segoe UI", 18, FontStyle.Bold), AutoSize = true });
        layout.Controls.Add(new Label { Text = "Optional services are off. Choose a local settings backup to restore.", AutoSize = true });
        var faults = InvalidSettings();
        layout.Controls.Add(new Label { Text = faults.Count == 0 ? "No unreadable settings files." : "Check " + string.Join(", ", faults),
            AutoSize = true, MaximumSize = new Size(555, 84), ForeColor = Color.Aquamarine, Padding = new Padding(0, 7, 0, 7) });
        var rows = SystemControlPlaneService.ListCheckpointsInternal();
        var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        foreach (var item in rows) list.Items.Add($"{item["createdAtIso"]}   {item["label"]}");
        layout.Controls.Add(list);
        var status = new Label { Text = "Close this window and launch UCC again to start normally.", AutoSize = true, Padding = new Padding(0, 8, 0, 8) };
        layout.Controls.Add(status);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var restore = new Button { Text = "Restore settings", AutoSize = true, ForeColor = Color.Black, BackColor = Color.Aquamarine, Enabled = false };
        var close = new Button { Text = "Close", AutoSize = true, ForeColor = Color.Black, BackColor = Color.White };
        list.SelectedIndexChanged += (_, _) => restore.Enabled = list.SelectedIndex >= 0;
        restore.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0 || MessageBox.Show(form, "Back up current settings and restore this snapshot?", "Restore UCC",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                var id = rows[list.SelectedIndex]["id"]?.ToString() ?? "";
                var result = JsonSerializer.SerializeToElement(SystemControlPlaneService.RestoreSnapshot(id));
                status.Text = result.GetProperty("message").GetString();
            }
            catch (Exception) { status.Text = "Restore failed. Check folder permissions and available space."; }
        };
        close.Click += (_, _) => form.Close();
        actions.Controls.AddRange(new Control[] { restore, close });
        layout.Controls.Add(actions);
        Application.Run(form);
    }
}
