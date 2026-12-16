using System;
using System.IO;
using System.Linq;
using OpenClipboard.Core;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckStorage(string path)
    {
        var group = new ClipGroup("临时组");
        long last;
        using (var history = new History(path))
        {
            Check(history.Inspect().Size > 0 && File.Exists(history.Inspect().Path), "on-demand database size");
            history.SaveGroup(group);
            var clip = history.Add(Text("一条"), group.Key);
            history.Add(Text("一条"));
            history.Remove([clip.Id], true);
            last = history.Add(Text("两条"), "Pinned").Id;
            history.AddSamples([Text("sample")]);
            history.RecordUse(true);
            history.RecordUse(false);
            history.RecordUse(true);
            history.Clear();
            Check(history.Usage.Added == 2 && history.Usage.Copies == 1 && history.Usage.Pastes == 2, "stats skip duplicates, samples and cleanup");
            Check(history.Items.Length == 2 && history.Items.Single(c => c.Hidden).Id == clip.Id, "hidden record retained");
            history.Save(new Preferences { Paused = true, Exclusions = "testapp" });
            var file = Path.Combine(path, "list.txt");
            File.WriteAllText(file, "第一行\n第二行");
            history.ImportLines(TextLines.Read(file), "All");
            Check(history.Usage.Added == 2, "import does not inflate usage");
        }
        using (var reloaded = new History(path))
        {
            Check(reloaded.Usage.Pastes == 2 && reloaded.Usage.Copies == 1 && reloaded.Usage.Added == 2, "encrypted totals reload");
            reloaded.Reset();
            Check(reloaded.Items.Length == 0 && reloaded.Groups.Length == 9 && reloaded.Usage.Copies == 0 &&
                reloaded.Usage.Pastes == 0 && reloaded.Usage.Added == 0, "reset includes groups, pins, hidden rows and usage");
            Check(reloaded.Settings.Paused && reloaded.Settings.Exclusions == "testapp", "preserve existing preferences and exclusions");
        }
        using var clean = new History(path);
        Check(clean.Items.Length == 0 && clean.Groups.Length == 9 && clean.Usage.Pastes == 0 && clean.Settings.Paused,
            "reset persists without touching preferences");
        Check(clean.Add(Text("新内容")).Id > last, "never reuse stale IDs on reset");
    }
}
