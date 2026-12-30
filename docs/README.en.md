# WeChat GIF Exporter

A small, unofficial Windows desktop app with a Chinese interface. Preview animated stickers already loaded in your own Weixin session, match a screenshot to an animation frame and save verified original GIFs.

[Download for Windows x64](https://github.com/Ration-Lee/wechat-gif-exporter/releases/latest/download/WeChatGifExporter.exe) · [Release notes and SHA-256](https://github.com/Ration-Lee/wechat-gif-exporter/releases/latest) · [简体中文](../README.md)

## Quick start

1. Open your own Windows Weixin client, bring the target sticker into view and let it play. Run the executable as the same Windows user.
2. Click **扫描微信** or press **F5**. The default scope is File Transfer Assistant. If a forwarded sticker has lost that marker, switch to **所有已加载表情** and scan again. The wider scope may show stickers from other conversations.
3. Select a row and choose **获取预览** to preview it. For a visual search, paste a screenshot with **Ctrl+V**, select **截图找图** or drop an image onto the window. Draw a tight box around one sticker. Check the ranked results before saving.
4. Choose **导出当前** to save the selected GIF or tick several rows to export a batch. Use **更改** to change the output folder. Verified files are saved with their original bytes. Conflicting files are never overwritten.

Repeated scans in one scope accumulate candidates in the window. Changing scope or clicking **清空** clears the list. This leaves Weixin and exported files intact.

## Scope and privacy

Scanning reads memory from the active desktop Weixin 4.x process of the current Windows user in the current session. The read may pass over other data. Only sticker metadata is parsed. The program does not modify Weixin, access the chat database, obtain keys, record memory dumps, store links on disk or upload screenshots.

Loading a preview, matching an image or exporting can request the original from the existing Weixin media link over HTTPS on `wxapp.tc.qq.com`. Redirects are disabled. Select **仅本地，不联网** to prohibit new image requests. Local cache entries may be smaller or in a proprietary format. An expired link or an evicted record may prevent recovery.

Tested with Windows Weixin 4.2.2.8 on x64 and .NET Framework 4.8. Other versions may change the format. Only animated GIFs within the safety limits are supported. The release is unsigned. Review the source and build locally if preferred. Please handle only content you are entitled to save. This project is independent of Tencent.

## Build

Run `.\build.cmd -Test` from the repository root on Windows. It uses the .NET Framework compiler and produces `bin\WeChatGifExporter.exe`. Tests are offline and use synthetic data. Please exclude personal information and media links from issue reports.

[MIT license](../LICENSE)
