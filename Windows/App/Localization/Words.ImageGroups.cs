namespace OpenClipboard;

public static partial class Words
{
    public static string ImageGroupInvalid => IsChinese ? "这组图片不完整，未读取其中的部分图片。" : "The image group is incomplete. No partial group was loaded.";
    public static string GroupTiffError => IsChinese ? "无法完整读取多页 TIFF，未保存部分页面。请检查图片或拆分后重试。" :
        "Could not load all TIFF pages. No partial copy was saved. Check the image or split it into smaller files.";
    public static string ImageGroupLimit => IsChinese ? "一组最多 64 张图片，合计不超过 12 MiB 和 9,600 万像素。" : "An image group can hold up to 64 images, 12 MiB and 96 million pixels in total.";
    public static string ImageGroupCaption => IsChinese ? "{0:N0} 张图片" : "{0:N0} images";
    public static string TiffBatchLimit => IsChinese ? "一次最多迁移 128 份多页 TIFF，请拆分后重试。" :
        "Import up to 128 multi-page TIFFs at a time. Split this transfer and try again.";
    public static string ImageGroupPosition => IsChinese ? "第 {0:N0} 张，共 {1:N0} 张" : "Image {0:N0} of {1:N0}";
    public static string CopyFrame => IsChinese ? "只复制当前图片（原尺寸 PNG）" : "Copy this image only (full-size PNG)";
    public static string SaveFrame => IsChinese ? "只保存当前图片（原尺寸 PNG）" : "Save this image only (full-size PNG)";
    public static string CopyFrameShort => IsChinese ? "复制这张" : "Copy this";
    public static string SaveFrameShort => IsChinese ? "保存这张" : "Save this";
    public static string AllPictures => IsChinese ? "复制整组" : "Copy all";
    public static string AllPicturesTip => IsChinese ? "复制整组图片（HTML 和 RTF）  Ctrl+C" : "Copy the entire group in HTML and RTF  Ctrl+C";
    public static string SaveGroupTip => IsChinese ? "保存整组图片  Ctrl+S" : "Save the entire group  Ctrl+S";
    public static string MarkFrame => IsChinese ? "标记当前图片  Ctrl+E" : "Annotate the current image  Ctrl+E";
    public static string ImageBatchLimit => IsChinese ? "一次最多处理 10,000 张图片，请减少选中项。" : "Select up to 10,000 images at a time.";
    public static string FirstImage => IsChinese ? "第一张图片" : "First image";
    public static string LastImage => IsChinese ? "最后一张图片" : "Last image";
    public static string ImageGroupCover => IsChinese ? "首张 {0} × {1}" : "First image {0} × {1}";
    public static string SplitImages => IsChinese ? "{0:N0} 组图片将按顺序拆成 {1:N0} 张 PNG。要保留整组请使用本机归档。" :
        "{0:N0} image groups will be split into {1:N0} PNGs in order. Use a local archive to keep groups intact.";
}
