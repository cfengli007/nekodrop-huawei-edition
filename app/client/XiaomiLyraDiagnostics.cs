// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop;

internal static class XiaomiLyraDiagnostics
{
    internal static int LoginWindow()
    {
        try
        {
            var app = new App();
            L.Use(app.Settings.Language);
            app.ApplyTheme();
            var window = new XiaomiLyraLoginWindow();
            window.ShowDialog();
            return window.Account is null ? 2 : 0;
        }
        catch (Exception error)
        {
            XiaomiLyraLog.Write(error.ToString());
            return 1;
        }
    }
}
