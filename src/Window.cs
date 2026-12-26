using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Windows.Forms;

partial class PriceMemoLive {
 sealed class WindowBoundsState {
  public int Left { get; set; }
  public int Top { get; set; }
  public int Width { get; set; }
  public int Height { get; set; }
  public bool Maximized { get; set; }
 }

 Rectangle lastNormalBounds;
 bool lastWasMaximized;
 bool pendingRestoreMaximized;
 bool boundsInitialized;

 string WindowBoundsFile {
  get { return Path.Combine(dir, "cache", "window-bounds.json"); }
 }

 internal static bool IsWindowBoundsVisible(Rectangle rect) {
  if (rect.Width < 400 || rect.Height < 300) return false;
  if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect))) return false;
  foreach (var s in Screen.AllScreens) {
   Rectangle overlap = Rectangle.Intersect(s.WorkingArea, rect);
   if (overlap.Width >= 120 && overlap.Height >= 80) return true;
  }
  return false;
 }

 Rectangle DefaultWindowBounds() {
  var area = Screen.FromPoint(Cursor.Position).WorkingArea;
  float scale;
  using (var g = CreateGraphics()) scale = g.DpiX / 96f;
  MinimumSize = new Size(Math.Min(area.Width, (int)(860 * scale)), Math.Min(area.Height, (int)(610 * scale)));
  int w = Math.Min((int)(area.Width * .94), (int)(1360 * scale));
  int h = Math.Min((int)(area.Height * .94), (int)(880 * scale));
  return new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
 }

 WindowBoundsState LoadWindowBoundsState() {
  try {
   if (!File.Exists(WindowBoundsFile)) return null;
   return Codec().Deserialize<WindowBoundsState>(File.ReadAllText(WindowBoundsFile));
  } catch (Exception) {
   return null;
  }
 }

 void TrackNormalBounds() {
  if (!boundsInitialized || IsDisposed || Disposing) return;
  if (WindowState == FormWindowState.Normal) {
   Rectangle cur = Bounds;
   if (cur.Width >= 400 && cur.Height >= 300 && IsWindowBoundsVisible(cur)) {
    lastNormalBounds = cur;
   }
   lastWasMaximized = false;
  } else if (WindowState == FormWindowState.Maximized) {
   Rectangle rb = RestoreBounds;
   if (rb.Width >= 400 && rb.Height >= 300 && IsWindowBoundsVisible(rb)) {
    lastNormalBounds = rb;
   }
   lastWasMaximized = true;
  }
 }

 void SaveWindowBounds() {
  if (!boundsInitialized) return;
  try {
   TrackNormalBounds();
   Rectangle toSave = lastNormalBounds;
   if (!IsWindowBoundsVisible(toSave)) return;
   var state = new WindowBoundsState {
    Left = toSave.Left,
    Top = toSave.Top,
    Width = toSave.Width,
    Height = toSave.Height,
    Maximized = lastWasMaximized
   };
   SaveAtomicUtf8(WindowBoundsFile, Codec().Serialize(state));
  } catch (Exception) { }
 }

 void ApplyPendingWindowState() {
  if (!pendingRestoreMaximized || IsDisposed) return;
  pendingRestoreMaximized = false;
  if (Visible && lastWasMaximized) {
   MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
   WindowState = FormWindowState.Maximized;
   UpdateFrame();
  }
 }

 void RestoreWindowBoundsOnShow() {
  pendingRestoreMaximized = false;
  Rectangle target = IsWindowBoundsVisible(lastNormalBounds) ? lastNormalBounds : DefaultWindowBounds();
  lastNormalBounds = target;
  if (lastWasMaximized) {
   WindowState = FormWindowState.Normal;
   Bounds = target;
   MaximizedBounds = Screen.FromRectangle(target).WorkingArea;
   WindowState = FormWindowState.Maximized;
  } else {
   WindowState = FormWindowState.Normal;
   Bounds = target;
  }
  UpdateFrame();
 }

 bool isDarkTheme = true;

 [DllImport("dwmapi.dll")]
 static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
 void Tint(int attribute, int rgb) { DwmSetWindowAttribute(Handle, attribute, ref rgb, 4); }
 void ApplyWindowThemeTint(bool dark) {
  if (SystemInformation.HighContrast || !IsHandleCreated || IsDisposed) return;
  try {
   if (dark) {
    Tint(20, 1); Tint(34, 0x3b2618); Tint(35, 0x1e130c); Tint(36, 0xf8fafc);
   } else {
    Tint(20, 0); Tint(34, 0xebe2d8); Tint(35, 0xfcfaf7); Tint(36, 0x2a1b12);
   }
  } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
 }
 protected override void OnHandleCreated(EventArgs e) {
  base.OnHandleCreated(e);
  if (SystemInformation.HighContrast) return;
  try {
   Tint(33, 2);
  } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
  ApplyWindowThemeTint(isDarkTheme);
 }
 [DllImport("user32.dll")] static extern bool ReleaseCapture();
 [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
 [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
 void UpdateFrame() {
  if (view != null && view.CoreWebView2 != null && !IsDisposed && view.Source != null && view.Source.AbsoluteUri == home)
   view.CoreWebView2.PostWebMessageAsJson(WindowState == FormWindowState.Maximized ? "{\"maximized\":true}" : "{\"maximized\":false}");
 }
 void FrameAction(string cmd) {
  if (cmd == "ready") { UpdateFrame(); return; }
  if (cmd == "close") { BeginInvoke((Action)Close); return; }
  if (cmd == "min") { SaveWindowBounds(); WindowState = FormWindowState.Minimized; return; }
  if (cmd == "max") {
   MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
   WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
   SaveWindowBounds();
   UpdateFrame();
   return;
  }
  int primaryButton = SystemInformation.MouseButtonsSwapped ? 2 : 1;
  if (GetAsyncKeyState(primaryButton) >= 0) return;
  var pos = Cursor.Position;
  if (cmd == "drag") {
   if (WindowState == FormWindowState.Maximized) {
    float scale = 1f;
    try { using (var g = CreateGraphics()) scale = g.DpiX / 96f; } catch (Exception) { }
    double percent = Width > 0 ? (double)(pos.X - Left) / Width : 0.5;
    WindowState = FormWindowState.Normal;
    Location = new Point(pos.X - (int)(Width * percent), pos.Y - (int)(22 * scale));
   }
   ReleaseCapture();
   int lParam = ((pos.Y & 0xFFFF) << 16) | (pos.X & 0xFFFF);
   SendMessage(Handle, 0xA1, (IntPtr)2, (IntPtr)lParam);
   SaveWindowBounds();
  } else {
   int edge;
   if (WindowState == FormWindowState.Normal && int.TryParse(cmd, out edge) && edge >= 1 && edge <= 8) {
    ReleaseCapture(); SendMessage(Handle, 0x112, (IntPtr)(0xF000 + edge), IntPtr.Zero);
    SaveWindowBounds();
   }
  }
 }
 void FitWindow() {
  FormBorderStyle = FormBorderStyle.None;
  Rectangle fallback = DefaultWindowBounds();
  Rectangle chosen = fallback;
  bool shouldMaximize = false;
  var saved = LoadWindowBoundsState();
  if (saved != null) {
   int w = Math.Max(MinimumSize.Width, saved.Width);
   int h = Math.Max(MinimumSize.Height, saved.Height);
   var candidate = new Rectangle(saved.Left, saved.Top, w, h);
   if (IsWindowBoundsVisible(candidate)) {
    chosen = candidate;
    shouldMaximize = saved.Maximized;
   }
  }
  StartPosition = FormStartPosition.Manual;
  Location = chosen.Location;
  Size = chosen.Size;
  lastNormalBounds = chosen;
  lastWasMaximized = shouldMaximize;
  pendingRestoreMaximized = shouldMaximize;
  boundsInitialized = true;
 }
}
