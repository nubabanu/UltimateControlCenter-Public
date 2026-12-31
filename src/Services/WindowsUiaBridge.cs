using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace UltimateControlCenter.Services;

public interface IDesktopUiaProvider
{
    IReadOnlyList<DesktopWindowInfo> ListTopLevelWindows();
    UiSnapshot CaptureForegroundSnapshot(int maxElements = 80, int maxDepth = 6, int timeoutMs = 1500);
    string FormatCompactTree(UiSnapshot snapshot, int maxChars = 4000);
}

/// <summary>
/// Pure C# COM interop bridge to Windows UIAutomationCore.dll (CUIAutomation) with zero WPF NuGet bloat.
/// Performs bounded BFS control discovery + DWM cloak filtering and formats compact trees (&lt;= 4,000 chars)
/// with unconditional password redaction.
/// </summary>
public sealed class WindowsUiaBridge : IDesktopUiaProvider
{
    private const int DWMWA_CLOAKED = 14;
    private const int UIA_ValuePatternId = 10002;
    private static readonly Guid ClsidCuiAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");

    private static readonly Dictionary<int, string> InteractiveControlTypes = new()
    {
        [50000] = "Button",
        [50002] = "CheckBox",
        [50003] = "ComboBox",
        [50004] = "Edit",
        [50005] = "Hyperlink",
        [50007] = "ListItem",
        [50008] = "List",
        [50009] = "Menu",
        [50010] = "MenuBar",
        [50011] = "MenuItem",
        [50013] = "RadioButton",
        [50015] = "Slider",
        [50016] = "Spinner",
        [50018] = "Tab",
        [50019] = "TabItem",
        [50020] = "Text",
        [50021] = "ToolBar",
        [50023] = "Tree",
        [50024] = "TreeItem",
        [50030] = "Document",
        [50031] = "SplitButton",
        [50036] = "DataItem"
    };

    public IReadOnlyList<DesktopWindowInfo> ListTopLevelWindows()
    {
        var results = new List<DesktopWindowInfo>(32);
        IntPtr fg = GetForegroundWindow();

        EnumWindows((hwnd, lParam) =>
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0) return true;

            var sb = new StringBuilder(len + 2);
            _ = GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;

            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (!GetWindowRect(hwnd, out UiaRect rect)) return true;
            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 40 || h < 20) return true;

            results.Add(new DesktopWindowInfo
            {
                Hwnd = hwnd.ToInt64(),
                Title = title,
                ProcessName = TryGetProcessName((int)pid),
                ProcessId = (int)pid,
                X = rect.Left,
                Y = rect.Top,
                Width = w,
                Height = h,
                IsForeground = hwnd == fg
            });
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public UiSnapshot CaptureForegroundSnapshot(int maxElements = 80, int maxDepth = 6, int timeoutMs = 1500)
    {
        IntPtr fg = GetForegroundWindow();
        var snap = new UiSnapshot
        {
            Hwnd = fg.ToInt64(),
            CapturedAtUtc = DateTime.UtcNow
        };

        if (fg == IntPtr.Zero) return snap;

        int len = GetWindowTextLengthW(fg);
        if (len > 0)
        {
            var sb = new StringBuilder(len + 2);
            _ = GetWindowTextW(fg, sb, sb.Capacity);
            snap.WindowTitle = sb.ToString().Trim();
        }
        _ = GetWindowThreadProcessId(fg, out uint pid);
        snap.ProcessName = TryGetProcessName((int)pid);
        if (GetWindowRect(fg, out UiaRect winRect))
        {
            snap.WindowX = winRect.Left;
            snap.WindowY = winRect.Top;
            snap.WindowWidth = Math.Max(0, winRect.Right - winRect.Left);
            snap.WindowHeight = Math.Max(0, winRect.Bottom - winRect.Top);
        }

        var sw = Stopwatch.StartNew();
        IUIAutomation? uia = null;
        IUIAutomationTreeWalker? walker = null;
        IUIAutomationElement? root = null;

        try
        {
            var comType = Type.GetTypeFromCLSID(ClsidCuiAutomation);
            if (comType == null) return snap;
            uia = Activator.CreateInstance(comType) as IUIAutomation;
            if (uia == null) return snap;

            if (uia.ElementFromHandle(fg, out root) != 0 || root == null)
                return snap;
            if (uia.get_ControlViewWalker(out walker) != 0 || walker == null)
                return snap;

            var queue = new Queue<(IUIAutomationElement Element, int Depth)>();
            queue.Enqueue((root, 0));
            root = null; // owned by queue now

            int nextId = 1;
            int visited = 0;
            const int maxVisited = 600;

            while (queue.Count > 0
                   && snap.Elements.Count < maxElements
                   && visited < maxVisited
                   && sw.ElapsedMilliseconds < timeoutMs)
            {
                var (el, depth) = queue.Dequeue();
                visited++;
                try
                {
                    if (depth > 0 && TryExtractNode(el, nextId, out var node))
                    {
                        snap.Elements.Add(node);
                        nextId++;
                    }

                    if (depth < maxDepth && snap.Elements.Count < maxElements)
                    {
                        IUIAutomationElement? child = null;
                        int childHr = walker.GetFirstChildElement(el, out child);
                        if (childHr == 0 && child != null)
                        {
                            int siblings = 0;
                            var cur = child;
                            while (cur != null && siblings < 60 && sw.ElapsedMilliseconds < timeoutMs)
                            {
                                queue.Enqueue((cur, depth + 1));
                                siblings++;
                                if (siblings >= 60 || sw.ElapsedMilliseconds >= timeoutMs)
                                    break;
                                IUIAutomationElement? next = null;
                                int nextHr = walker.GetNextSiblingElement(cur, out next);
                                if (nextHr != 0)
                                {
                                    ReleaseComQuiet(next);
                                    next = null;
                                }
                                cur = next;
                            }
                        }
                        else if (child != null)
                        {
                            ReleaseComQuiet(child);
                        }
                    }
                }
                catch
                {
                    // Elevated/UIPI or transient element gone — skip cleanly
                }
                finally
                {
                    ReleaseComQuiet(el);
                }
            }

            while (queue.Count > 0)
                ReleaseComQuiet(queue.Dequeue().Element);
        }
        catch
        {
            // Graceful window-metadata-only fallback when COM access is denied
        }
        finally
        {
            ReleaseComQuiet(root);
            ReleaseComQuiet(walker);
            ReleaseComQuiet(uia);
        }

        return snap;
    }

    public string FormatCompactTree(UiSnapshot snapshot, int maxChars = 4000)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        int cap = Math.Max(120, maxChars);
        var sb = new StringBuilder(Math.Min(cap, 4096));
        sb.Append("Window: \"").Append(SanitizeInline(snapshot.WindowTitle, 120))
          .Append("\" (").Append(SanitizeInline(snapshot.ProcessName, 48)).Append(")\n");

        foreach (var el in snapshot.Elements)
        {
            string name = SanitizeInline(el.Name, 80);
            string autoId = string.IsNullOrWhiteSpace(el.AutomationId) ? "" : $" id={SanitizeInline(el.AutomationId, 32)}";
            string valPart = "";
            if (el.IsPassword)
                valPart = " val=[PASSWORD_REDACTED]";
            else if (!string.IsNullOrWhiteSpace(el.Value))
                valPart = $" val=\"{SanitizeInline(el.Value, 48)}\"";

            string disPart = el.IsEnabled ? "" : " [disabled]";
            string line = $"[#{el.Id}] {el.ControlType} \"{name}\"{autoId}{valPart} ({el.X},{el.Y},{el.Width},{el.Height}){disPart}\n";

            if (sb.Length + line.Length + 24 > cap)
            {
                const string suffix = "...(truncated)";
                if (sb.Length + suffix.Length <= cap)
                    sb.Append(suffix);
                break;
            }
            sb.Append(line);
        }

        return sb.Length > cap ? sb.ToString(0, cap) : sb.ToString();
    }

    private static bool TryExtractNode(IUIAutomationElement el, int id, out UiaElementNode node)
    {
        node = null!;
        if (el.get_CurrentControlType(out int controlTypeId) != 0)
            return false;
        if (!InteractiveControlTypes.TryGetValue(controlTypeId, out string? controlType))
            return false;

        _ = el.get_CurrentIsOffscreen(out bool isOffscreen);
        if (isOffscreen) return false;

        _ = el.get_CurrentBoundingRectangle(out UiaRect rect);
        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;
        if (w <= 0 || h <= 0) return false;

        _ = el.get_CurrentName(out string? name);
        _ = el.get_CurrentAutomationId(out string? autoId);
        _ = el.get_CurrentIsEnabled(out bool isEnabled);
        _ = el.get_CurrentIsPassword(out bool isPassword);

        // Skip unlabeled generic Text/List containers with no useful text
        if (controlType is "Text" or "List" or "Menu" or "MenuBar" or "ToolBar" or "Tab" or "Tree"
            && string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(autoId))
            return false;

        string val = "";
        if (!isPassword && controlType is "Edit" or "ComboBox" or "Document")
        {
            if (el.GetCurrentPattern(UIA_ValuePatternId, out object? patObj) == 0 && patObj != null)
            {
                try
                {
                    if (patObj is IUIAutomationValuePattern vp && vp.get_CurrentValue(out string? v) == 0)
                        val = v ?? "";
                }
                catch { }
                finally { ReleaseComQuiet(patObj); }
            }
        }

        node = new UiaElementNode
        {
            Id = id,
            ControlType = controlType,
            Name = name ?? "",
            AutomationId = autoId ?? "",
            Value = isPassword ? "" : val,
            IsPassword = isPassword,
            IsEnabled = isEnabled,
            X = rect.Left,
            Y = rect.Top,
            Width = w,
            Height = h
        };
        return true;
    }

    private static string SanitizeInline(string? text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string single = text.Replace("\r", " ").Replace("\n", " ").Replace("\"", "'").Trim();
        return single.Length > maxLen ? single[..maxLen] + "…" : single;
    }

    private static string TryGetProcessName(int pid)
    {
        if (pid <= 4) return "";
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch { return ""; }
    }

    private static void ReleaseComQuiet(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }

    // =========================================================================
    // Win32 + Minimal Verified COM Interfaces (from Windows SDK UIAutomationClient.h)
    // =========================================================================
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out UiaRect lpRect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential)]
    private struct UiaRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int CompareElements(IntPtr el1, IntPtr el2, out int areSame);
        [PreserveSig] int CompareRuntimeIds(IntPtr runtimeId1, IntPtr runtimeId2, out int areSame);
        [PreserveSig] int GetRootElement(out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPoint(long pt, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement element);
        [PreserveSig] int GetRootElementBuildCache(IntPtr cacheRequest, out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandleBuildCache(IntPtr hwnd, IntPtr cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPointBuildCache(long pt, IntPtr cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElementBuildCache(IntPtr cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int CreateTreeWalker(IntPtr pCondition, out IUIAutomationTreeWalker walker);
        [PreserveSig] int get_ControlViewWalker(out IUIAutomationTreeWalker walker);
    }

    [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTreeWalker
    {
        [PreserveSig] int GetParentElement(IUIAutomationElement element, out IUIAutomationElement parent);
        [PreserveSig] int GetFirstChildElement(IUIAutomationElement element, out IUIAutomationElement first);
        [PreserveSig] int GetLastChildElement(IUIAutomationElement element, out IUIAutomationElement last);
        [PreserveSig] int GetNextSiblingElement(IUIAutomationElement element, out IUIAutomationElement next);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out IntPtr runtimeId);
        [PreserveSig] int FindFirst(int scope, IntPtr condition, out IUIAutomationElement found);
        [PreserveSig] int FindAll(int scope, IntPtr condition, out IntPtr found);
        [PreserveSig] int FindFirstBuildCache(int scope, IntPtr condition, IntPtr cacheRequest, out IUIAutomationElement found);
        [PreserveSig] int FindAllBuildCache(int scope, IntPtr condition, IntPtr cacheRequest, out IntPtr found);
        [PreserveSig] int BuildUpdatedCache(IntPtr cacheRequest, out IUIAutomationElement updatedElement);
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, out object retVal);
        [PreserveSig] int GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue, out object retVal);
        [PreserveSig] int GetCachedPropertyValue(int propertyId, out object retVal);
        [PreserveSig] int GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue, out object retVal);
        [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
        [PreserveSig] int GetCachedPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
        [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
        [PreserveSig] int GetCachedPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object patternObject);
        [PreserveSig] int GetCachedParent(out IUIAutomationElement parent);
        [PreserveSig] int GetCachedChildren(out IntPtr children);
        [PreserveSig] int get_CurrentProcessId(out int retVal);
        [PreserveSig] int get_CurrentControlType(out int retVal);
        [PreserveSig] int get_CurrentLocalizedControlType([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentAcceleratorKey([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentAccessKey([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentHasKeyboardFocus([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentIsKeyboardFocusable([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentIsEnabled([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentClassName([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentHelpText([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentCulture(out int retVal);
        [PreserveSig] int get_CurrentIsControlElement([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentIsContentElement([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentIsPassword([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentNativeWindowHandle(out IntPtr retVal);
        [PreserveSig] int get_CurrentItemType([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentIsOffscreen([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentOrientation(out int retVal);
        [PreserveSig] int get_CurrentFrameworkId([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentIsRequiredForForm([MarshalAs(UnmanagedType.Bool)] out bool retVal);
        [PreserveSig] int get_CurrentItemStatus([MarshalAs(UnmanagedType.BStr)] out string retVal);
        [PreserveSig] int get_CurrentBoundingRectangle(out UiaRect retVal);
    }

    [ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        [PreserveSig] int SetValue([MarshalAs(UnmanagedType.BStr)] string val);
        [PreserveSig] int get_CurrentValue([MarshalAs(UnmanagedType.BStr)] out string retVal);
    }
}
