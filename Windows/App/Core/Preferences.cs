using System;
using System.Linq;
using System.Runtime.Serialization;

namespace OpenClipboard.Core;

[DataContract]
internal sealed class Preferences
{
    [DataMember] public bool Paused { get; set; }
    [DataMember] public bool AutoPaste { get; set; } = true;
    [DataMember] public bool PlainText { get; set; }
    [DataMember] public bool NearPointer { get; set; }
    [DataMember] public bool FloatInTaskbar { get; set; }
    [DataMember] public bool Images { get; set; } = true;
    [DataMember] public bool Files { get; set; } = true;
    [DataMember] public string Theme { get; set; } = "System";
    [DataMember] public int Limit { get; set; } = 300;
    [DataMember] public string HotKey { get; set; } = HotKeys.Default;
    [DataMember] public string Exclusions { get; set; } = "1Password, KeePass, KeePassXC, Bitwarden, Enpass, LastPass";

    public Preferences Clone() => (Preferences)MemberwiseClone();

    public bool IsExcluded(string process)
    {
        if (string.IsNullOrWhiteSpace(Exclusions)) return false;
        if (string.IsNullOrEmpty(process)) return true;
        return Exclusions.Split(new[] { ',', '，', ';', '\n', '；' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(name => string.Equals(name.Trim(), process, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name.Trim(), process + ".exe", StringComparison.OrdinalIgnoreCase));
    }

    public void Validate()
    {
        if (Theme is not ("Light" or "Dark")) Theme = "System";
        if (Limit is not (100 or 300 or 500 or 1000)) Limit = 300;
        if (!HotKeys.Options.Contains(HotKey)) HotKey = HotKeys.Default;
        Exclusions ??= "";
    }
}

internal static class HotKeys
{
    public const string Default = "Ctrl + Alt + V";
    public static readonly string[] Options = [Default, "Ctrl + Alt + C", "Ctrl + Alt + Space", "Alt + Shift + V"];
}
