using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static readonly byte[] VectorLake = Encoding.UTF8.GetBytes("""
        <svg xmlns="http://www.w3.org/2000/svg" width="720" height="420" viewBox="0 0 720 420">
          <title>湖畔 · 晚风</title>
          <defs>
            <linearGradient id="sky" x1="0" y1="0" x2="0" y2="1">
              <stop stop-color="#5255AD"/>
              <stop offset=".48" style="stop-color:#E8A4BC"/>
              <stop offset=".91" stop-color="#FFCF8F"/>
            </linearGradient>
            <linearGradient id="lake" x2="0" y2="1">
              <stop stop-color="#BC8FBC"/>
              <stop offset="1" stop-color="#434695"/>
            </linearGradient>
            <radialGradient id="glow">
              <stop stop-color="#FFF2AB"/>
              <stop offset="1" stop-opacity="0" stop-color="#FFA85E"/>
            </radialGradient>
            <clipPath id="frame"><rect width="720" height="420" rx="36"/></clipPath>
          </defs>
          <g clip-path="url(#frame)">
            <rect width="720" height="250" fill="url(#sky)"/>
            <circle cx="470" cy="170" r="175" fill="url(#glow)"/>
            <circle cx="470" cy="170" r="54" fill="#FFF3C8"/>
            <path fill="#BC7EA5" d="M0 232L112 142 221 208 345 134 504 236 621 175 720 208V270H0Z"/>
            <path fill="#795CA1" d="M0 185L85 150 254 244 336 228 394 248 587 179 636 140 720 166V279H0Z"/>
            <path fill="#514583" d="M0 181Q113 158 308 257H0Z M549 253L692 169 721 182V266H549Z"/>
            <rect width="720" height="172" y="248" fill="url(#lake)"/>
            <g stroke="#FFD9A4" stroke-linecap="round" fill="none" stroke-width="5">
              <path d="M430 254h78m-104 7h87m-63 8h98m-53 12h69m-140 9h91m-30 19h57m-142 8h70"/>
              <path opacity=".54" d="M364 265h20m8 12h24m-77 24h82m-15 32h107m-35 17h90m-133 12h45m-80 16h45"/>
            </g>
            <path fill="#2D3064" d="M0 198Q70 205 147 251L298 292H0Z M720 190Q625 250 564 276L720 271Z"/>
            <path fill="#191F49" d="M0 277Q149 297 286 387L484 420H0Z M720 291L644 351 527 400 454 420H720Z"/>
            <g transform="translate(170 104) scale(1.2)" fill="none" stroke="#33305D" stroke-width="2.4" stroke-linecap="round">
              <path d="M0 0Q12 -2 16 7Q21 -3 33 -5 M50 -16Q58 -19 62 -12Q67 -20 73 -21"/>
            </g>
          </g>
        </svg>
        """);

    private static void CheckVectorRendering(bool screenshots)
    {
        static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
        var lake = SvgDocument.Parse(VectorLake);
        Check(lake.Width == 720 && lake.Height == 420 && lake.References.Count == 4, "static local SVG");
        var mixed = SvgDocument.Parse(Bytes("<svg width='24pt' height='1em'><text>湖<tspan>畔</tspan>日落</text></svg>"));
        Check(mixed.Width == 32 && mixed.Height == 16 && mixed.Root.Children[0].Children.Select(n => n.Tag)
            .SequenceEqual(["#text", "tspan", "#text"]), "preserve mixed text order and physical units");
        foreach (string invalid in new[]
        {
            "", "<svg", "<svg><g/></svg><svg/>", "<!DOCTYPE svg><svg/>", "<?xml-stylesheet type='text/css'?><svg/>",
            "<html/>", "<svg xmlns='urn:other'/>", "<svg><g xmlns='urn:other'/></svg>", "<svg><image/></svg>",
            "<svg><script>alert(1)</script></svg>", "<svg><style/></svg>", "<svg><foreignObject/></svg>",
            "<svg><animate/></svg>", "<svg onload='hi'/>", "<svg xml:base='file:///c:/'/>",
            "<svg><path style='fill:url(https://example.org)'/></svg>", "<svg fill='url(#x) url(#y)'/>",
            "<svg style='fill:url( #x);filter:none'/>", "<svg stroke='U r l(https://x)' filter='none'/>",
            "<svg><linearGradient href='https://example.org'/></svg>", "<svg><g mask='url(#x)'/></svg>",
            "<svg width='0'/>", "<svg viewBox='0 0 20 0'/>", "<svg width='NaN'/>", "<svg height='16385' width='1'/>",
            "<svg width='4096' height='4096'/>", "<svg><g id='a'/><g id='a'/></svg>", "<svg/>" + "\0",
            "<svg>" + string.Concat(Enumerable.Repeat("<g/>", 4096)) + "</svg>",
            "<svg>" + string.Concat(Enumerable.Repeat("<g>", 64)) + string.Concat(Enumerable.Repeat("</g>", 64)) + "</svg>"
        }) Fails<InvalidDataException>(() => SvgDocument.Parse(Bytes(invalid)), "unsupported SVG must not enter snapshots");
        Fails<InvalidDataException>(() => SvgDocument.Parse([0xff, 0xf1]), "UTF-8 only");
        Fails<InvalidDataException>(() => ArtworkProcess.ReadVector(new byte[SvgDocument.Limit + 1], default), "vector byte cap");
        Fails<OperationCanceledException>(() => ArtworkProcess.ReadVector(VectorLake, new(true)), "skip already cancelled artwork");
        var picture = ArtworkProcess.ReadVector(VectorLake, default);
        Check(picture.PixelWidth == 1600 && picture.PixelHeight == 933 && picture.IsFrozen, "scaled isolated vector");
        Check(Pixel(picture, 1, 1).A == 0 && Pixel(picture, 1044, 377) == Color.FromRgb(255, 243, 200) &&
            Pixel(picture, 700, 26).B > Pixel(picture, 700, 26).R, "rounded clip, sun and vertical sky");
        if (screenshots)
        {
            Directory.CreateDirectory(".build/previews");
            File.WriteAllBytes(".build/previews/vector-lake.png", Pictures.AsPng(picture));
        }
        const string shapes = """
            <svg viewBox="10 5 40 40" width="80" height="40">
              <g transform="translate(20 10) scale(2)" stroke="none" fill="#f00">
                <rect width="4" height="4" />
                <circle cx="10" cy="2" r="2" fill="#168c"/>
                <ellipse cx="8" cy="9" rx="3" ry="1.5" style="fill:rgb(2, 235, 3)"/>
                <polygon points="0,8 4,8 4,12 0,12" opacity="0.5"/>
              </g>
              <text x="20" y="40" font-size="5" font-weight="700" fill="teal">春<tspan fill="#346">日</tspan></text>
              <line x1="10" x2="50" y1="7" y2="7" stroke="#fff" stroke-width="1" stroke-dasharray="5 5"/>
            </svg>
            """;
        var check = ArtworkProcess.ReadVector(Bytes(shapes), default);
        Check(check.PixelWidth == 1600 && check.PixelHeight == 800 && Pixel(check, 680, 180) == Colors.Red &&
            Pixel(check, 120, 170).A == 0 && Pixel(check, 1000, 180).A == 204 && Pixel(check, 920, 460).G == 235 &&
            Pixel(check, 680, 500).A is 127 or 128, "viewbox aspect, transform order, percent alpha, polygon and inherited styles");
        Check(Pixel(check, 450, 40) == Colors.White && Pixel(check, 550, 40).A == 0, "stroke dash units");
        Fails<InvalidDataException>(() => ArtworkProcess.ReadVector(Bytes("<svg><path d='M0w'/></svg>"), default), "bad path stays in worker");
        Fails<InvalidDataException>(() => ArtworkProcess.ReadVector(Bytes("<svg><rect fill='url(#gone)'/></svg>"), default), "missing reference");
        using var stop = new CancellationTokenSource(1);
        Fails<OperationCanceledException>(() => ArtworkProcess.ReadVector(VectorLake, stop.Token), "stop a running SVG process");
    }
}
