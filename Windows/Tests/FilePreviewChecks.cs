using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckFilePreviews(string root)
    {
        Directory.CreateDirectory(root);
        foreach (string path in new[] { @"\\server\share\readme.md", @"\\?\C:\text.md", @"\\.\pipe\test.txt",
            "file:///C:/note.txt", @"C:readme.md", @"C:\a\..\b.png", @"D:\con.txt", @"D:\COM¹.txt", @"D:\lpt3 .log",
            @"C:\temp:alt.txt", @"C:\temp\.\note.txt", @"C:\temp\one.\two.txt", @"D:\\one.md", @"E:\a.exe", @"E:\link.lnk" })
            Check(FilePreview.Identify(path) == FileContent.Path, "only support local document paths");
        Check(FilePreview.Identify(@"C:\工作计划 2026\旅拍.JpG") == FileContent.Image &&
            FilePreview.Identify(@"E:\file.html") == FileContent.Text, "recognize supported file types");
        FilePreview Read(string path) => FilePreview.Read(path, CancellationToken.None);
        var note = Path.Combine(root, "笔记-测试.md");
        const string body = "行一\r\n\t简体字及 emoji ✨🌇";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            File.WriteAllText(note, body, encoding);
            var preview = Read(note);
            Check(preview.Text == body && preview.Image == null && preview.Size == new FileInfo(note).Length,
                "recognize text encoding and preserve original lines");
        }
        File.WriteAllText(note, new string('x', FilePreview.TextLimit - 1) + "🍊🍊", new UTF8Encoding(false));
        var truncated = Read(note);
        Check(truncated.Text == new string('x', FilePreview.TextLimit - 1) && truncated.Description.Contains("64 KiB"),
            "prefix discards partial UTF8 scalar");
        File.WriteAllText(note, new string('x', FilePreview.TextLimit / 2 - 2) + "🌇", Encoding.Unicode);
        Check(Read(note).Text == new string('x', FilePreview.TextLimit / 2 - 2), "prefix discards partial UTF16 pair");
        File.WriteAllBytes(note, [97, 0, 98]);
        Fails<InvalidDataException>(() => Read(note), "binary text");
        File.WriteAllBytes(note, [97, 0xe8, 0x80]);
        Fails<InvalidDataException>(() => Read(note), "invalid UTF-8 suffix");
        File.WriteAllBytes(note, []);
        Fails<InvalidDataException>(() => Read(note), "empty");
        File.Delete(note);
        Fails<FileNotFoundException>(() => Read(note), "moved file");
        Directory.CreateDirectory(note);
        Fails<InvalidDataException>(() => Read(note), "directory");
        string leaflet = Path.Combine(root, "行程.pDf");
        File.WriteAllBytes(leaflet, SamplePdf());
        var doc = Read(leaflet);
        Check(doc.Description == "PDF" && doc.PdfBytes?.Length == SamplePdf().Length &&
            doc.Text == null && doc.Image == null, "PDF opt-in yields unrendered document");
        File.WriteAllText(leaflet, "not a PDF");
        Fails<InvalidDataException>(() => Read(leaflet), "file with a false PDF extension");
        using (var file = File.Create(leaflet)) file.SetLength(PdfData.Limit + 1L);
        Fails<InvalidDataException>(() => Read(leaflet), "reject before allocating an oversized PDF");
        File.Delete(leaflet);
        string photo = Path.Combine(root, "相片.png");
        File.WriteAllBytes(photo, Pixels());
        var image = FilePreview.Load(photo, CancellationToken.None).GetAwaiter().GetResult();
        Check(image.Text == null && image.Image is { IsFrozen: true, PixelWidth: 2, PixelHeight: 1 },
            "worker produces frozen raster");
        foreach (var codec in new BitmapEncoder[] { new JpegBitmapEncoder(), new BmpBitmapEncoder(), new GifBitmapEncoder() })
        {
            codec.Frames.Add(BitmapFrame.Create(image.Image!));
            using (var file = File.Create(photo)) codec.Save(file);
            Check(Read(photo).Image is { PixelWidth: 2 }, "identify raster from file header");
        }
        Fails<OperationCanceledException>(() => FilePreview.Load(photo, new CancellationToken(true)).GetAwaiter().GetResult(),
            "pre-cancelled file preview");
        File.WriteAllText(photo, "not an image");
        Fails<InvalidDataException>(() => Read(photo), "wrong signature");
        using (var file = File.Create(photo)) file.SetLength(Clip.MaxImage + 1L);
        Fails<InvalidDataException>(() => Read(photo), "reject before allocating an oversized image");
        File.Delete(photo);
        Check(!File.Exists(photo), "no file handle retained");
    }
}
