using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public interface IPilotLlmClient
{
    Task<(bool Ok, string RawJson, string ProviderUsed, string? Error)> CompleteStepAsync(
        string systemPrompt,
        string userPrompt,
        string? imageDataUri,
        PcPilotConfig cfg,
        CancellationToken ct);
}

/// <summary>
/// DPI-aware Set-of-Mark ([#]) screenshot annotator, target cropper for Tier-2 approval cards,
/// strict JSON action parser, and flexible per-PC LLM router (Custom Gateway fail-closed by default
/// or automatic delegation to AiHybridRouterAndVisionService including zero-key ucc_cloud_turbo).
/// </summary>
public sealed class DesktopVisionAnnotator : IPilotLlmClient
{
    private static readonly HttpClient PilotHttp = DohResilientNetwork.CreateResilientHttpClient(TimeSpan.FromSeconds(45));
    private static readonly JsonSerializerOptions ParseOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AiHybridRouterAndVisionService? _hybridRouter;

    public DesktopVisionAnnotator(AiHybridRouterAndVisionService? hybridRouter)
    {
        _hybridRouter = hybridRouter;
    }

    public static Bitmap CaptureDesktopBitmap(Rectangle? region = null)
    {
        Rectangle bounds = region ?? System.Windows.Forms.SystemInformation.VirtualScreen;
        if (bounds.Width < 32 || bounds.Height < 32)
            bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        bounds.Width = Math.Clamp(bounds.Width, 64, 7680);
        bounds.Height = Math.Clamp(bounds.Height, 64, 4320);

        var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        return bmp;
    }

    public static byte[] RenderSetOfMarkJpeg(
        Bitmap source,
        IReadOnlyList<UiaElementNode> elements,
        int maxDimension = 1280,
        long jpegQuality = 78,
        int originX = 0,
        int originY = 0)
    {
        ArgumentNullException.ThrowIfNull(source);
        int origW = Math.Max(1, source.Width);
        int origH = Math.Max(1, source.Height);
        double scale = 1.0;
        if (origW > maxDimension || origH > maxDimension)
            scale = Math.Min((double)maxDimension / origW, (double)maxDimension / origH);

        int targetW = Math.Max(1, (int)Math.Round(origW * scale));
        int targetH = Math.Max(1, (int)Math.Round(origH * scale));

        using var canvas = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawImage(source, 0, 0, targetW, targetH);

            if (elements != null && elements.Count > 0)
            {
                using var boxPen = new Pen(Color.FromArgb(230, 255, 196, 0), 2f);
                using var badgeBrush = new SolidBrush(Color.FromArgb(235, 18, 22, 30));
                using var textBrush = new SolidBrush(Color.FromArgb(255, 255, 230, 120));
                using var font = new Font("Segoe UI", 9f, FontStyle.Bold);

                foreach (var el in elements)
                {
                    if (el.Width <= 0 || el.Height <= 0) continue;
                    float rx = (float)((el.X - originX) * scale);
                    float ry = (float)((el.Y - originY) * scale);
                    float rw = (float)(el.Width * scale);
                    float rh = (float)(el.Height * scale);
                    if (rx + rw < 0 || ry + rh < 0 || rx >= targetW || ry >= targetH) continue;

                    g.DrawRectangle(boxPen, rx, ry, Math.Max(4f, rw), Math.Max(4f, rh));
                    string tag = $"#{el.Id}";
                    var sz = g.MeasureString(tag, font);
                    float bx = Math.Clamp(rx, 0f, Math.Max(0f, targetW - sz.Width - 4f));
                    float by = Math.Clamp(ry - sz.Height, 0f, Math.Max(0f, targetH - sz.Height - 2f));
                    g.FillRectangle(badgeBrush, bx, by, sz.Width + 4f, sz.Height);
                    g.DrawString(tag, font, textBrush, bx + 2f, by);
                }
            }
        }

        return EncodeJpeg(canvas, jpegQuality);
    }

    public static byte[] CropTargetPreviewJpeg(Bitmap source, int centerX, int centerY, int cropSize = 260)
    {
        ArgumentNullException.ThrowIfNull(source);
        int size = Math.Clamp(cropSize, 80, 640);
        int half = size / 2;
        int left = Math.Clamp(centerX - half, 0, Math.Max(0, source.Width - 1));
        int top = Math.Clamp(centerY - half, 0, Math.Max(0, source.Height - 1));
        int w = Math.Clamp(size, 1, source.Width - left);
        int h = Math.Clamp(size, 1, source.Height - top);

        using var crop = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(crop))
        {
            g.DrawImage(source, new Rectangle(0, 0, w, h), new Rectangle(left, top, w, h), GraphicsUnit.Pixel);
            int cx = Math.Clamp(centerX - left, 0, w - 1);
            int cy = Math.Clamp(centerY - top, 0, h - 1);
            using var pen = new Pen(Color.FromArgb(240, 255, 64, 64), 2.5f);
            g.DrawEllipse(pen, cx - 14, cy - 14, 28, 28);
            g.DrawLine(pen, cx - 22, cy, cx + 22, cy);
            g.DrawLine(pen, cx, cy - 22, cx, cy + 22);
        }

        return EncodeJpeg(crop, 80);
    }

    public static (bool Ok, PilotAction? Action, string? Error) ParsePilotActionResponse(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return (false, null, "Empty LLM response.");

        string cleaned = rawText.Trim();
        // Strip optional <think>...</think> blocks emitted by reasoning models
        int thinkEnd = cleaned.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (thinkEnd >= 0)
            cleaned = cleaned[(thinkEnd + "</think>".Length)..].Trim();

        // Strip optional markdown fences
        if (cleaned.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNl = cleaned.IndexOf('\n');
            if (firstNl >= 0) cleaned = cleaned[(firstNl + 1)..];
            int lastFence = cleaned.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) cleaned = cleaned[..lastFence];
            cleaned = cleaned.Trim();
        }

        int openIdx = cleaned.IndexOf('{');
        int closeIdx = cleaned.LastIndexOf('}');
        if (openIdx < 0 || closeIdx <= openIdx)
            return (false, null, "Response did not contain a valid JSON action object.");

        string jsonSlice = cleaned[openIdx..(closeIdx + 1)];
        try
        {
            var action = JsonSerializer.Deserialize<PilotAction>(jsonSlice, ParseOpts);
            if (action == null || string.IsNullOrWhiteSpace(action.Kind))
                return (false, null, "Parsed action object is missing required 'kind' field.");
            action.Kind = action.Kind.Trim().ToLowerInvariant();
            return (true, action, null);
        }
        catch (Exception ex)
        {
            return (false, null, $"Invalid action JSON: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string RawJson, string ProviderUsed, string? Error)> CompleteStepAsync(
        string systemPrompt,
        string userPrompt,
        string? imageDataUri,
        PcPilotConfig cfg,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        bool wantsCustom = cfg.PreferredProviderMode.Equals("custom_gateway", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(cfg.CustomGatewayUrl);

        if (wantsCustom)
        {
            var customRes = await CallCustomGatewayAsync(systemPrompt, userPrompt, imageDataUri, cfg, ct);
            if (customRes.Ok)
                return customRes;

            if (!cfg.AllowCloudEdgeFallback)
            {
                return (false, "", "custom_gateway",
                    $"Custom gateway unreachable (fail-closed: cloud edge fallback is disabled): {customRes.Error}");
            }
        }

        if (_hybridRouter == null)
        {
            return (false, "", "none",
                wantsCustom
                    ? "Custom gateway failed and no hybrid router is attached (fail-closed)."
                    : "No AI hybrid router available.");
        }

        return await _hybridRouter.CompletePilotStepAsync(
            systemPrompt,
            userPrompt,
            imageDataUri,
            requireVision: !string.IsNullOrWhiteSpace(imageDataUri),
            ct: ct);
    }

    private static async Task<(bool Ok, string RawJson, string ProviderUsed, string? Error)> CallCustomGatewayAsync(
        string systemPrompt,
        string userPrompt,
        string? imageDataUri,
        PcPilotConfig cfg,
        CancellationToken ct)
    {
        string baseUrl = cfg.CustomGatewayUrl.Trim().TrimEnd('/');
        string endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/chat/completions";
        string model = string.IsNullOrWhiteSpace(cfg.CustomGatewayModel) ? "ucc-mi300x-95b" : cfg.CustomGatewayModel.Trim();

        object userContent = string.IsNullOrWhiteSpace(imageDataUri)
            ? userPrompt
            : new object[]
            {
                new { type = "text", text = userPrompt },
                new { type = "image_url", image_url = new { url = imageDataUri } }
            };

        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["temperature"] = 0.1,
            ["max_tokens"] = 600,
            ["messages"] = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent }
            }
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(cfg.CustomGatewayApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.CustomGatewayApiKey.Trim());

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(35));
            using var resp = await PilotHttp.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                string body = "";
                try { body = (await resp.Content.ReadAsStringAsync(cts.Token)).Trim(); if (body.Length > 200) body = body[..200]; } catch { }
                return (false, "", $"custom_gateway ({model})", $"HTTP {(int)resp.StatusCode}{(string.IsNullOrEmpty(body) ? "" : $": {body}")}");
            }

            string rawBody = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(rawBody);
            string reply = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(reply))
                return (false, "", $"custom_gateway ({model})", "Empty reply from custom gateway.");

            return (true, reply, $"custom_gateway ({model})", null);
        }
        catch (Exception ex)
        {
            return (false, "", $"custom_gateway ({model})", ex.Message);
        }
    }

    private static byte[] EncodeJpeg(Bitmap bmp, long quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ms = new MemoryStream();
        if (codec != null)
        {
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Clamp(quality, 40L, 95L));
            bmp.Save(ms, codec, encParams);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }
}
