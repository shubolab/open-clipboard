using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace OpenClipboard.Core;

internal enum Kind { Text, Link, Image, Files, Color, Pdf }

internal sealed partial class Clip
{
    // Inline styles, draft buffers and alternate representations stay bounded
    // separately from a plain CF_UNICODETEXT record. Its full UTF-16 cost fits
    // the original v1 database reader, including when rolling back the app.
    public const int MaxText = 512 * 1024;
    internal const int MaxCapturedText = 6 * 1024 * 1024;
    internal bool LongText => bodyKind == Kind.Text && Text.Length > MaxText;
    private bool transient;
    // Persist paths as CRLF-separated UTF-16. Count the separators as well,
    // independent of the limit for prose or editor drafts.
    internal const int MaxFiles = 10000, MaxPathText = 2 * 1024 * 1024;
    public const int MaxImage = 12 * 1024 * 1024;
    public long Id { get; private set; }
    public DateTime CopiedUtc { get; private set; }
    public bool Pinned { get; private set; }
    public bool Hidden { get; private set; }
    public bool Sample { get; private set; }
    public string Source { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string[] Groups { get; private set; } = [];
    public string[] SuggestedFormats { get; private set; } = [];
    internal PasteNowFields? Portable { get; private set; }
    // Null on pre-index rich rows only. A checked fragment with no bookmark
    // needs no more attachment reads during subsequent launches.
    internal Bookmark[]? LinkIndex { get; private set; }
    internal Bookmark[] Bookmarks => LinkIndex ?? [];
    internal bool? LinkConflict { get; private set; }
    private bool LinkFallback => bodyKind == Kind.Link && Bookmarks.Length == 0 &&
        Digest.StartsWith("Rich1:", StringComparison.Ordinal);
    internal bool BlockedLink => LinkFallback && LinkConflict != false;
    internal bool NeedsBookmarkIndex => HasFormatting && (LinkIndex == null || LinkFallback && LinkConflict == null ||
        LinkIndex.Length > 1 && LinkIndex.Any(b => !b.Indexed));
    internal bool Annotated => Title.Length != 0 || Groups.Length != 0 || SuggestedFormats.Length != 0 || LinkIndex != null || Portable != null;
    public bool Protected => Pinned || Groups.Length > 0;
    public string Text { get; private set; } = "";
    public string Digest { get; private set; } = "";
    private Kind bodyKind;
    private Kind? displayKind;
    internal Kind ArchiveKind => Bookmarks.Length == 0 ? bodyKind : Kind.Link;
    internal bool MarkedColor => ArchiveKind == Kind.Color || ArchiveKind == Kind.Text && !LongText && ColorValue.AlphaText(Text);
    public Kind Kind { get => Bookmarks.Length != 0 ? Kind.Link : BlockedLink ? Kind.Text : displayKind ?? bodyKind;
        private set => bodyKind = value; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public byte[]? Thumbnail { get; private set; }
    public int Cost { get; private set; }
    public FileSlot[] FileImages { get; private set; } = [];
    public int SnapshotBytes { get; private set; }
    internal int HistoryBytes => AttachmentCost + (Portable?.Bytes ?? 0);
    public int TotalBytes => HistoryBytes + SnapshotBytes;

    internal Clip WithImages(FileSlot[] images)
    {
        if (images == FileImages) return this;
        var item = (Clip)MemberwiseClone();
        item.FileImages = images;
        item.SnapshotBytes = images.Sum(slot => slot.Size);
        return item;
    }

    // The prefix is part of the encrypted v1 digest. Older builds can still
    // read the plain fallback without loading or interpreting the attachment.
    public bool HasFormatting => Editable && Digest.StartsWith("Rich1:", StringComparison.Ordinal);
    internal bool Binary => Kind is Kind.Image or Kind.Pdf;
    internal bool Attached => Binary || HasFormatting;
    public bool Editable => Kind is Kind.Text or Kind.Link or Kind.Color;
    public string[] Paths => Kind == Kind.Files ? Text.Split(["\r\n"], StringSplitOptions.None) : [];
    public int FileCount { get; private set; }
    public string KindName => Words.IsChinese ? ChineseKind : EnglishKind;
    internal string ChineseKind => Kind switch
    {
        Kind.Link => "链接", Kind.Files => "文件", Kind.Image => Vector ? "SVG 图片" : "图片", Kind.Pdf => "PDF", Kind.Color => "颜色", _ => HasFormatting ? "富文本" : "文本"
    };

    internal string EnglishKind => Kind switch
    {
        Kind.Link => "Link", Kind.Files => "File", Kind.Image => Vector ? "SVG image" : "Image",
        Kind.Pdf => "PDF", Kind.Color => "Color", _ => HasFormatting ? "Rich text" : "Text"
    };

    private static readonly Regex Hex = new(@"\A#(?:[a-fA-F0-9]{3}|[a-fA-F0-9]{6})\z");

    // Color recognition changes how a result is shown, never the v1 type
    // prefix, source text, rich payload or digest used for deduplication.
    internal Clip WithColors(HexRecognition mode)
    {
        if (bodyKind is not (Kind.Text or Kind.Color) || LongText) return this;
        Kind? presentation = bodyKind switch
        {
            Kind.Color when mode == HexRecognition.Off => Kind.Text,
            Kind.Text when mode != HexRecognition.Off && ColorValue.AlphaText(Text) => Kind.Color,
            Kind.Text when mode == HexRecognition.IncludeBare &&
                Text.Trim() is { Length: 6 } code && code.All(Uri.IsHexDigit) => Kind.Color,
            _ => null
        };
        if (displayKind == presentation) return this;
        var copy = (Clip)MemberwiseClone();
        copy.displayKind = presentation;
        return copy;
    }

    internal static Clip FromPlainText(string text, string source)
    {
        if (text.Length <= MaxText) return FromText(text, source);
        if (text.Length > MaxCapturedText) throw new InvalidDataException(Words.TextTooLong);
        ValidateText(text);
        return Create(Kind.Text, text, source, Encoding.Unicode.GetBytes(text));
    }

    public static Clip FromText(string text, string source, byte[]? formatting = null)
    {
        if (text.Length > MaxText) throw new InvalidDataException(Words.MaxText);
        ValidateText(text);
        string value = text.Trim();
        Kind kind = Kind.Text;
        if (Hex.IsMatch(value)) kind = Kind.Color;
        else if (TextOutput.Links(value).Length > 0) kind = Kind.Link;
        var clip = Create(kind, text, source, Encoding.Unicode.GetBytes(text));
        if (formatting != null)
        {
            using var sha = SHA256.Create();
            clip.Digest = "Rich1:" + clip.Digest + ":" + Convert.ToBase64String(sha.ComputeHash(formatting));
            clip.Cost += formatting.Length;
            clip.SetBookmarks(formatting);
        }
        return clip;
    }

    private void SetBookmarks(byte[] formatting)
    {
        LinkIndex = StyledText.ReadBookmarks(Text, formatting, out bool conflict);
        LinkConflict = LinkFallback ? conflict : null;
    }

    internal Clip IndexBookmarks(byte[] formatting)
    {
        var item = (Clip)MemberwiseClone();
        item.SetBookmarks(formatting);
        return item;
    }

    public static Clip FromFiles(string[] paths, string source)
    {
        if (paths.Length is 0 or > MaxFiles ||
            paths.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 32768 || p.IndexOfAny(['\r', '\n', '\0']) >= 0))
            throw new InvalidDataException(Words.UnsupportedFiles);
        if (PathLength(paths) > MaxPathText)
            throw new InvalidDataException(Words.LargePaths);
        string text = string.Join("\r\n", paths);
        var item = Create(Kind.Files, text, source, Encoding.Unicode.GetBytes(text));
        item.FileCount = paths.Length;
        return item;
    }

    internal static long PathLength(string[] paths) =>
        paths.Length == 0 ? 0 : paths.Sum(p => (long)p.Length) + 2L * (paths.Length - 1);

    // Multi-selection is transient. It can be larger than one capture but
    // must be rejected as a whole before materializing paths or opening OLE.
    internal static bool CanTransferFiles(Clip[] clips) => clips.Length != 0 &&
        clips.All(c => c.Kind == Kind.Files) && clips.Sum(c => (long)c.FileCount) <= MaxFiles &&
        clips.Sum(c => (long)c.Text.Length + 2) - 2 <= TextOutput.MaxBytes / 2;

    internal static Clip TextSelection(Clip[] clips, bool plain, System.Threading.CancellationToken token)
    {
        string text = plain ? TextOutput.CombinePlain(clips, token) : TextOutput.Combine(clips, c => c.Text, token);
        if (text.Length <= MaxText) return FromText(text, "Open Clipboard");
        token.ThrowIfCancellationRequested();
        var item = Create(Kind.Text, text, "Open Clipboard", Encoding.Unicode.GetBytes(text));
        item.transient = true;
        return item;
    }

    internal static Clip FileSelection(Clip[] clips)
    {
        if (!CanTransferFiles(clips))
            throw new InvalidOperationException(Words.SelectionFileLimits);
        string text = string.Join("\r\n", clips.Select(c => c.Text));
        var item = Create(Kind.Files, text, "Open Clipboard", Encoding.Unicode.GetBytes(text));
        item.FileCount = clips.Sum(c => c.FileCount);
        return item;
    }

    public static Clip FromImage(byte[] png, string source, bool thumbnail = true)
    {
        if (png.Length > MaxImage) throw new InvalidDataException(Words.ImageSizeMB);
        var clip = Create(Kind.Image, "", source, png);
        var (width, height) = Pictures.Dimensions(png);
        clip.Width = width;
        clip.Height = height;
        if (thumbnail) clip.Thumbnail = Pictures.AsPng(Pictures.Decode(png, 240));
        return clip;
    }

    internal static Clip FromPdf(byte[] bytes, string source, string format)
    {
        if (!PdfData.Complete(bytes)) throw PdfData.Invalid();
        return Create(Kind.Pdf, PdfData.Format(format) ?? throw PdfData.Invalid(), source, bytes);
    }

    private static void ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException(Words.EnterText);
        if (text.IndexOf('\0') >= 0) throw new InvalidDataException(Words.NulText);
    }

    private static string Fingerprint(Kind kind, byte[] data)
    {
        using var sha = SHA256.Create();
        return kind + ":" + Convert.ToBase64String(sha.ComputeHash(data));
    }

    internal bool MatchesImage(byte[] data) =>
        Kind == Kind.Image && data.Length == Cost && (Vector ?
            Digest.EndsWith(":" + Fingerprint(Kind, data), StringComparison.Ordinal) : Digest == Fingerprint(Kind, data));

    internal bool MatchesPdf(byte[] data) =>
        Kind == Kind.Pdf && data.Length == Cost && PdfData.Complete(data) && Digest == Fingerprint(Kind.Pdf, data);

    private static Clip Create(Kind kind, string text, string source, byte[] data)
    {
        return new Clip
        {
            Text = text, Kind = kind, Source = source, CopiedUtc = DateTime.UtcNow,
            Digest = Fingerprint(kind, data),
            Cost = data.Length
        };
    }

    public Clip With(long? id = null, DateTime? time = null, bool? pinned = null, bool? sample = null,
        string? title = null, string[]? groups = null, bool? hidden = null, string[]? suggestedFormats = null,
        Bookmark[]? linkIndex = null, bool? linkConflict = null, PasteNowFields? portable = null)
    {
        var item = (Clip)MemberwiseClone();
        item.Id = id ?? Id;
        item.CopiedUtc = time ?? CopiedUtc;
        item.Pinned = pinned ?? Pinned;
        item.Sample = sample ?? Sample;
        item.Title = title ?? Title;
        item.Groups = groups ?? Groups;
        item.SuggestedFormats = suggestedFormats ?? SuggestedFormats;
        item.LinkIndex = linkIndex ?? LinkIndex;
        item.LinkConflict = linkConflict ?? LinkConflict;
        item.Portable = portable ?? Portable;
        // Removing the last ordinary membership must never strand the clip.
        item.Hidden = item.Groups.Length > 0 && (hidden ?? Hidden);
        return item;
    }

    public byte[] Serialize()
    {
        if (transient) throw new InvalidDataException(Words.BatchSingle);
        if (Kind == Kind.Files && Text.Length > MaxPathText) throw new InvalidDataException(Words.LargePaths);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write((byte)1);
        // Older clients can still open the v1 database. As with Rich1, the
        // digest identifies the attachment. A legacy reader sees its format
        // name, never the raw bytes as text or a pretend filesystem path.
        writer.Write((byte)(bodyKind == Kind.Pdf || Vector || IsImageGroup ? Kind.Text : bodyKind));
        writer.Write(Sample);
        writer.Write(Source);
        writer.Write(Digest);
        writer.Write(Text);
        writer.Write(Cost);
        writer.Write(Width);
        writer.Write(Height);
        writer.Write(Thumbnail?.Length ?? 0);
        if (Thumbnail != null) writer.Write(Thumbnail);
        return stream.ToArray();
    }

    public static Clip Deserialize(byte[] bytes, long id, long ticks, bool pinned)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        if (reader.ReadByte() != 1) throw new InvalidDataException();
        var clip = new Clip
        {
            Id = id, CopiedUtc = new DateTime(ticks, DateTimeKind.Utc), Pinned = pinned,
            Kind = (Kind)reader.ReadByte(), Sample = reader.ReadBoolean(), Source = reader.ReadString(),
            Digest = reader.ReadString(), Text = reader.ReadString(), Cost = reader.ReadInt32(),
            Width = reader.ReadInt32(), Height = reader.ReadInt32()
        };
        int length = reader.ReadInt32();
        clip.RestoreVector(length);
        clip.RestoreGroup(length);
        if (clip.Kind == Kind.Text && clip.Digest.StartsWith("Pdf:", StringComparison.Ordinal))
            clip.Kind = Kind.Pdf;
        if (clip.Kind == Kind.Pdf && (clip.Width != 0 || clip.Height != 0 || length != 0 ||
            PdfData.Format(clip.Text) != clip.Text || clip.Cost > PdfData.HistoryLimit ||
            !clip.Digest.StartsWith("Pdf:", StringComparison.Ordinal))) throw PdfData.Invalid();
        if (length != stream.Length - stream.Position || length < 0 || clip.Cost <= 0 ||
            clip.Cost > MaxImage || !Enum.IsDefined(typeof(Kind), clip.Kind))
            throw new InvalidDataException();
        if (length > 0) clip.Thumbnail = reader.ReadBytes(length);
        if (clip.Editable && clip.Text.Length > MaxText &&
            (!clip.LongText || clip.Text.Length > MaxCapturedText || clip.Cost != clip.Text.Length * 2 ||
             clip.HasFormatting || length != 0 || clip.Text.IndexOf('\0') >= 0)) throw new InvalidDataException();
        if (clip.Kind == Kind.Files)
        {
            if (clip.Text.Length > MaxPathText) throw new InvalidDataException(Words.LargePaths);
            int count = 1;
            for (int i = 0; (i = clip.Text.IndexOf('\n', i)) >= 0; ++i)
                if (++count > MaxFiles) throw new InvalidDataException(Words.TooManyFiles);
            clip.FileCount = count;
        }
        return clip;
    }
}

internal sealed class Entry(Clip item, byte[]? attachment = null, FileSnapshot[]? snapshots = null)
{
    public Clip Item { get; } = snapshots is { Length: > 0 } ? item.WithImages(FileSnapshot.Index(item, snapshots)) : item;
    public FileSnapshot[] Snapshots { get; } = snapshots ?? [];
    public byte[]? Attachment { get; } = attachment;
    private VectorImage? vector;
    internal VectorImage? Vector => Item.Vector && Attachment != null ? vector ??= Item.VerifiedVector(Attachment) : null;
    private ImageGroup? group;
    private byte[]? cover;
    internal ImageGroup? Group => Item.IsImageGroup ? group ??= ImageGroup.Verified(Item, Attachment) : null;
    public byte[]? Image => Item.IsImageGroup ? cover ??= Group!.Read(0) : Item.Kind == Kind.Image ? Vector?.Png ?? Attachment : null;

    internal byte[] PictureBytes(int index)
    {
        if (Group is ImageGroup group) return group.Read(index);
        if (index != 0 || Image is not { } bytes || !Item.MatchesImage(bytes))
            throw new InvalidDataException(Words.SelectImageAgain);
        return bytes;
    }

    internal Entry Frame(int index)
    {
        if (!Item.IsImageGroup && index == 0 && Item.Kind == Kind.Image) return this;
        var png = PictureBytes(index);
        return new Entry(Clip.FromImage(png, Item.Source, thumbnail: false), png);
    }
    public byte[]? Pdf => Item.Kind == Kind.Pdf ? Attachment : null;

    internal static Entry FromPdf(byte[] bytes, string source, string format) =>
        new(Clip.FromPdf(bytes, source, format), bytes);

    public static Entry FromText(string text, string source, byte[]? html, byte[]? rtf)
    {
        var formatting = TextFormats.Pack(html, rtf);
        return new Entry(Clip.FromText(text, source, formatting), formatting);
    }
}
