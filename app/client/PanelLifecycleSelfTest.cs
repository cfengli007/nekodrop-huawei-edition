// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NekoDrop;

/// <summary>
/// Offline self-test for the main panel's window life (#272). The panel keeps
/// one window between clicks; when that window loses its HwndSource, WPF throws
/// "the root Visual cannot have a parent" from Window.Show(), inside the
/// WinForms message loop a tray click runs in. The panel must rebuild instead.
/// </summary>
static class PanelLifecycleSelfTest
{
    public static int Run(App app)
    {
        var failures = 0;
        void Check(bool cond, string label)
        {
            if (cond) return;
            Console.Error.WriteLine("FAIL " + label);
            failures++;
        }

        void Pump() => app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        // 1. A first click builds the window and shows it.
        Check(app.OpenPanelForTest(), "the first click opens the panel");
        var first = app.Window;
        Check(first is { IsVisible: true }, "the panel is on screen");
        Check(first!.HasShown, "the shown window is marked as shown");
        Pump();
        Check(PresentationSource.FromVisual(first) is not null, "the shown window has a source");

        // 2. A click that hides it keeps the window: the next click reuses it.
        first.Hide();
        Pump();
        Check(!first.IsVisible, "the panel hides");
        Check(app.OpenPanelForTest(), "a hidden panel opens again");
        Check(ReferenceEquals(app.Window, first), "a hidden panel keeps its window");
        Check(PresentationSource.FromVisual(first) is not null, "a hidden window keeps its source");

        // 3. The idle release closes the window; the next click builds a new one.
        app.Window!.Hide();
        Pump();
        app.ReleasePanelForTest();
        Check(app.Window is null, "the release forgets the window");
        Check(app.OpenPanelForTest(), "the panel opens after a release");
        Check(app.Window is not null && !ReferenceEquals(app.Window, first), "a released panel is rebuilt");

        // 4. The reported state: the window is still cached but its HwndSource is
        //    gone. Reusing it would throw; the click must rebuild it instead.
        var lost = app.Window!;
        var hwnd = new WindowInteropHelper(lost).Handle;
        HwndSource.FromHwnd(hwnd)?.Dispose();
        Pump();
        Check(PresentationSource.FromVisual(lost) is null, "the window really lost its source");
        var threw = false;
        try { app.OpenPanelForTest(); }
        catch (Exception e) { threw = true; Console.Error.WriteLine($"      reused a dead window: {e.GetType().Name}: {e.Message}"); }
        Check(!threw, "a click on a window without a source does not throw");
        Check(app.Window is not null && !ReferenceEquals(app.Window, lost), "the dead window is replaced");
        Check(app.Window is { IsVisible: true }, "the replacement is on screen");
        Pump();
        Check(PresentationSource.FromVisual(app.Window!) is not null, "the replacement has a source");

        app.Window!.Hide();
        Pump();
        app.ReleasePanelForTest();
        Console.WriteLine(failures == 0 ? "panel-selftest: OK" : $"panel-selftest: {failures} failure(s)");
        return failures;
    }
}
