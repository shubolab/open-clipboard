namespace OpenClipboard;

public static partial class Words
{
    public static string WordSeries => IsChinese ? "逐条粘贴至 Word" : "Paste in sequence into Word";
    public static string WordSequenceHelp => IsChinese
        ? "按显示顺序逐条粘贴，每条后换行，间隔约一秒。切换窗口、输入、复制或重开历史会停止。Ctrl+C 可整批复制。"
        : "Paste in order about a second apart, with a paragraph after each clip. Switching windows, using input, copying or reopening history stops the sequence. Ctrl+C copies the batch.";
    public static string WordBatchLimit => IsChinese
        ? "一次最多发送 10,000 项，请减少选中内容。"
        : "Send up to 10,000 items at once. Select fewer clips.";
    public static string DocumentStep => IsChinese ? "正在粘贴第 {0} / {1} 项…" : "Pasting item {0} of {1}…";
    public static string WordStopped => IsChinese
        ? "已停止粘贴，已发送 {0} / {1} 项。"
        : "Paste stopped. Sent {0} of {1} items.";
    public static string WordBreakStopped => IsChinese
        ? "已发送 {0} / {1} 项。最后一次换行未发送，粘贴已停止。"
        : "Sent {0} of {1} items. Stopped before the last paragraph break.";
}
