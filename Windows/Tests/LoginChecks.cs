using System;
using System.IO;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // The test product has its own component, key, install root and
    // non-executable shortcut folder. It cannot address the production app.
    private static int InspectTestStartup(Guid id, string action)
    {
        string name = "OpenClipboard.SignInTest." + id.ToString("N");
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
        string program = Path.Combine(root, "Open Clipboard", "OpenClipboard.exe");
        var login = new LoginStartup(id.ToString("B").ToUpperInvariant(),
            @"HKEY_CURRENT_USER\Software\shubolab\" + name, program,
            action == "conflict" ? program : Path.Combine(root, "TestLinks", "Open Clipboard (shubolab).lnk"));
        var state = action switch
        {
            "enable" => login.Set(true),
            "disable" => login.Set(false),
            "conflict" => login.Set(true),
            _ => login.Query()
        };
        var expected = action switch
        {
            "enable" => LoginStatus.On,
            "disable" => LoginStatus.Off,
            _ => (LoginStatus)Enum.Parse(typeof(LoginStatus), action, true)
        };
        Console.WriteLine($"Test feature {action} -> {state.Status} {state.Error}");
        return state.Status == expected && string.IsNullOrEmpty(state.Error) ? 0 : 1;
    }
}
