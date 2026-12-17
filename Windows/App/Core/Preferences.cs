using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace OpenClipboard.Core;

internal enum ViewMode { Rich, Compact, Grid }
internal enum FloatingButtons { Both, Window, Pin }
internal enum UiLanguage { System, Chinese, English }
internal enum ResumeMode { UnlessCopied, Always, Reset }
internal enum CaptureTone { Drop, Wood, Bell, Glass, Pluck, Bubble, Soft, Pair }
internal enum WatchMode { Notifications, Adaptive, TenthSecond, HalfSecond, Second }
internal enum HexRecognition { WithHash, IncludeBare, Off }

[DataContract]
internal sealed class Preferences
{
    [DataMember(EmitDefaultValue = false)] public WatchMode Watch { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool PlayCaptureSound { get; set; }
    [DataMember(EmitDefaultValue = false)] public CaptureTone Tone { get; set; }
    [DataMember] public bool Paused { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool OfferRestart { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool WarnLowMemory { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool SkipRestartSuggestions { get; set; }
    // Absent means an upgrade. Only a brand-new interactive profile needs this.
    [DataMember] public bool WelcomePending { get; set; }
    [DataMember] public bool AutoPaste { get; set; } = true;
    [DataMember] public bool PlainText { get; set; }
    [DataMember(EmitDefaultValue = false)] public HexRecognition HexMode { get; set; }
    [DataMember] public TextModifier FormatKey { get; set; }
    internal PasteKeys PasteKeys => new(this);
    // Older versions always promoted reused records. A missing field is
    // false when deserialized, so only new profiles keep their original time.
    [DataMember] public bool KeepOrder { get; set; } = true;
    // A nullable choice distinguishes existing installations with the
    // near-pointer toggle from an explicit new placement preference.
    [DataMember] private bool NearPointer { get; set; }
    [DataMember(EmitDefaultValue = false)] private PanelAnchor? placement;
    [DataMember(EmitDefaultValue = false)] private bool hideTrayIcon;
    public bool HideTrayIcon
    {
        get => hideTrayIcon;
        set
        {
            hideTrayIcon = value;
            if (value && Anchor == PanelAnchor.Taskbar) Anchor = PanelAnchor.Pointer;
        }
    }
    // Keep the tray accessible until the user's own shortcut works again.
    // A fallback chord is not necessarily known to the user.
    internal bool TrayVisible(string shortcut) => !hideTrayIcon || shortcut.Length == 0 || shortcut != HotKey;
    internal IEnumerable<PanelAnchor> AnchorOptions => hideTrayIcon
        ? [PanelAnchor.Previous, PanelAnchor.Pointer, PanelAnchor.Center]
        : [PanelAnchor.Previous, PanelAnchor.Pointer, PanelAnchor.Taskbar, PanelAnchor.Center];
    public PanelAnchor Anchor
    {
        get => placement ?? (NearPointer ? PanelAnchor.Pointer : PanelAnchor.Previous);
        set
        {
            placement = hideTrayIcon && value == PanelAnchor.Taskbar ? PanelAnchor.Pointer : value;
            NearPointer = placement == PanelAnchor.Pointer;
        }
    }
    [DataMember] public bool FloatInTaskbar { get; set; }
    [DataMember(EmitDefaultValue = false)] public FloatingButtons PanelButtons { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool RecallStandalone { get; set; }
    // Missing on upgrades, which have always shown all nine defaults.
    [DataMember(EmitDefaultValue = false)] public bool HideExtraGroups { get; set; }
    [DataMember] public Dictionary<string, ViewMode>? Views { get; set; }
    [DataMember] public bool Vim { get; set; }
    [DataMember] public bool HideFooter { get; set; }
    [DataMember] public ResumeMode Resume { get; set; }
    [DataMember] public bool Images { get; set; } = true;
    [DataMember] public bool Files { get; set; } = true;
    [DataMember] public bool FileImages { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool LoadWebPages { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool FetchLinkTitles { get; set; }
    // Missing in old DataContract payloads => false, preserving old merged file lists.
    [DataMember] public bool SplitFiles { get; set; } = true;
    [DataMember] public bool KeepLargeExcel { get; set; }
    [DataMember] public int ItemMiB { get; set; } = 16;
    [DataMember] public Exclusion[] Rules { get; set; } = [];
    [DataMember] public string Theme { get; set; } = "System";
    [DataMember(EmitDefaultValue = false)] public UiLanguage Language { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool OriginalRichColors { get; set; }
    [DataMember] public int Limit { get; set; } = 300;
    // Older payloads deserialize the missing field to zero. Never tighten the
    // aggregate budget of a user's existing history as a side effect of upgrade.
    [DataMember] public int HistoryMiB { get; set; } = 128;
    internal long HistoryBytes => (HistoryMiB == 0 ? Capacity.MaxMiB : HistoryMiB) * (long)Capacity.MiB;
    // Positive values count exact days. Negative values count calendar months.
    // Missing fields in older preferences deserialize to zero (no age limit).
    [DataMember] public int Retention { get; set; }

    public DateTime Cutoff(DateTime utcNow) => Retention switch
    {
        0 => DateTime.MinValue,
        > 0 => utcNow.AddDays(-Retention),
        _ => utcNow.ToLocalTime().AddMonths(Retention).ToUniversalTime()
    };
    [DataMember] public string HotKey { get; set; } = HotKeys.Default;
    [DataMember] public string QuickKey { get; set; } = "";
    [DataMember] public string PauseKey { get; set; } = "";
    [DataMember] public string PointerKey { get; set; } = "";
    [DataMember] public string ClearClipboardKey { get; set; } = "";
    [DataMember] public string ClearHistoryKey { get; set; } = "";
    [DataMember] public string InspectorKey { get; set; } = "";
    // Absence inherits the Windows bindings. An empty value turns off one action.
    [DataMember(EmitDefaultValue = false)] public Dictionary<string, string>? PanelBindings { get; set; }
    // The data contract serializer bypasses field initializers on load.
    // Pre-0.83 profiles inherited Ctrl+J unless explicitly cleared or remapped.
    [DataMember] private bool optionalGroupShortcut = true;
    [DataMember] public NumberModifier Numbers { get; set; }
    [DataMember] public bool QuickFromView { get; set; }
    [DataMember] public string Exclusions { get; set; } = "1Password, KeePass, KeePassXC, Bitwarden, Enpass, LastPass";

    public Preferences Clone()
    {
        var copy = (Preferences)MemberwiseClone();
        copy.Rules = (Exclusion[])Rules.Clone();
        if (PanelBindings != null) copy.PanelBindings = new Dictionary<string, string>(PanelBindings);
        if (Views != null) copy.Views = new Dictionary<string, ViewMode>(Views);
        return copy;
    }

    public ViewMode ViewFor(string key) =>
        Views != null && Views.TryGetValue(key, out var view) && Enum.IsDefined(typeof(ViewMode), view)
            ? view : key switch { "Text" => ViewMode.Compact, "Image" => ViewMode.Grid, _ => ViewMode.Rich };

    private ProcessNames.Index? excluded;
    public bool IsExcluded(string process)
    {
        var cached = excluded;
        if (cached == null || cached.Text != Exclusions) excluded = cached = new ProcessNames.Index(Exclusions);
        return cached.Matches(process);
    }

    public void Validate()
    {
        if (!Enum.IsDefined(typeof(WatchMode), Watch)) Watch = WatchMode.Notifications;
        if (!Enum.IsDefined(typeof(CaptureTone), Tone)) Tone = CaptureTone.Drop;
        if (!Enum.IsDefined(typeof(ResumeMode), Resume)) Resume = ResumeMode.UnlessCopied;
        if (!Enum.IsDefined(typeof(PanelAnchor), Anchor)) Anchor = PanelAnchor.Previous;
        if (hideTrayIcon && Anchor == PanelAnchor.Taskbar) Anchor = PanelAnchor.Pointer;
        if (!Enum.IsDefined(typeof(FloatingButtons), PanelButtons)) PanelButtons = FloatingButtons.Both;
        if (!Enum.IsDefined(typeof(HexRecognition), HexMode)) HexMode = HexRecognition.WithHash;
        if (Theme is not ("Light" or "Dark")) Theme = "System";
        if (!Enum.IsDefined(typeof(UiLanguage), Language)) Language = UiLanguage.System;
        if (Limit is < 1 or > 10000) Limit = 300;
        if (HistoryMiB is < 0 or > Capacity.MaxMiB) HistoryMiB = 0;
        if (Retention > 36500 || Retention < 0 && Retention is not (-1 or -2 or -6 or -12)) Retention = 0;
        if (!Enum.IsDefined(typeof(NumberModifier), Numbers)) Numbers = NumberModifier.Alt;
        if (!Enum.IsDefined(typeof(TextModifier), FormatKey)) FormatKey = TextModifier.Shift;
        HotKeys.Normalize(this);
        if (!optionalGroupShortcut)
        {
            PanelKeys.KeepLegacyGroupShortcut(this);
            optionalGroupShortcut = true;
        }
        PanelKeys.Normalize(this);
        Exclusions ??= "";
        Rules ??= [];
        Exclusion.CheckAll(Rules);
        for (int i = 0; i < Rules.Length; ++i) Rules[i] = RuleSuggestion.UpgradeImages(Rules[i]);
        if (ItemMiB is < 0 or > 16) ItemMiB = 16;
    }
}
