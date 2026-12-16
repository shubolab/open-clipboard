namespace OpenClipboard;

public static partial class Words
{
    public static string ImageGroupInvalid => IsChinese ? "这组图片不完整，未读取其中的部分图片。" : "The image group is incomplete. No partial group was loaded.";
    public static string ImageGroupLimit => IsChinese ? "一组最多 64 张图片，合计不超过 12 MiB 和 9,600 万像素。" : "An image group can hold up to 64 images, 12 MiB and 96 million pixels in total.";
    public static string ImageGroupCaption => IsChinese ? "{0:N0} 张图片" : "{0:N0} images";
    public static string ImageGroupPosition => IsChinese ? "第 {0:N0} 张，共 {1:N0} 张" : "Image {0:N0} of {1:N0}";
    public static string ImageGroupCover => IsChinese ? "首张 {0} × {1}" : "First image {0} × {1}";
}
