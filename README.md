# SnipRelay

![SnipRelay icon](sniprelay.png)

一个小巧、免费、便携的 Windows 截图工具：**截图 · 钉图 · OCR 识别文字 · 翻译**。
免安装（.NET Framework 是 Windows 自带的），低内存（C# WinForms，不用 Electron）。
便携 zip 版自带 Tesseract 离线 OCR 引擎（中英），不依赖 Windows 语言包、不联网也能识别。

A tiny, free, portable screenshot tool for Windows: capture, pin, OCR, translate.
No installer, low memory. The portable zip bundles the Tesseract OCR engine
(Chinese + English) for fully offline recognition.

## 下载 Download

到 [Releases](../../releases) 下载 **`sniprelay-portable.zip`**（推荐，自带离线 OCR），
解压后双击 `sniprelay.exe` 即可，不要把 exe 单独拖出来（`tesseract` 文件夹要和它同目录）。
也有单文件 `sniprelay.exe`（无内置 Tesseract，OCR 走 Windows 内置/ocr.space/AI）。
程序常驻系统托盘，首次运行会弹出使用说明。所有设置在托盘右键菜单的「设置」里改。

Grab **`sniprelay-portable.zip`** from [Releases](../../releases), unzip, run
`sniprelay.exe` (keep the `tesseract` folder next to it). A single-file exe
without the bundled engine is also provided.

## 使用方法

| 操作 | 说明 |
|---|---|
| **Ctrl+Shift+A** | 区域截图：屏幕冻结，拖拽选区，Esc / 右键取消（热键可在设置里改） |
| **Ctrl+Shift+F** | 全屏截图（所有显示器） |
| 双击托盘图标 | 区域截图 |
| 右键托盘图标 | 设置 / 使用说明 / 开机自启 / 退出 |

截图后出现工具条：

- **💾 保存** — 保存 PNG/JPEG。设置里定了保存目录就直接存进去，没定则弹出另存为
- **📋 复制** — 复制图片到剪贴板，可直接粘贴到微信、Word、浏览器
- **📌 钉住** — 截图悬浮在所有窗口最前面：拖动移动，滚轮缩放，
  Ctrl+滚轮调透明度，双击关闭，右键菜单可复制/保存/OCR/翻译
- **🔤 OCR** — 识别图片里的文字，结果窗口可一键复制，并标明用了哪个引擎
- **🌐 翻译** — 先 OCR 再翻译，中文→英文、其他→中文（目标语言可在设置改），
  结果窗口标明 OCR 引擎和翻译服务，可一键复制译文

## OCR：四级引擎自动回退

按顺序尝试，任一成功即用；全部失败时会列出每一级的失败原因，不会静默。

1. **Tesseract 离线 OCR**（便携 zip 版自带）— 开源引擎
   [Tesseract](https://github.com/tesseract-ocr/tesseract)（Apache-2.0，
   UB-Mannheim Windows 构建）+ tessdata_fast 中英语言数据。
   完全离线、不上传图片、不依赖 Windows 语言包，解压即用。
   CI 每次构建都会用打包的引擎识别测试图自测，断言通过才发布。
2. **Windows 内置 OCR**（`Windows.Media.Ocr`）— 离线、免费。
   需要 Windows 10+ 且系统装有对应语言的 OCR 语言包（见下方 FAQ）。
   程序会先把小图放大再识别，提高小字准确率（参考 ShareX 的 scale factor 做法）。
3. **ocr.space 免费 API** — 默认用共享演示 key `helloworld`（限流）。
   到 <https://ocr.space/ocrapi/freekey> 免费申请自己的 key 填入设置更稳定。
   上传前自动放大 + JPEG 压缩。
4. **AI 视觉** — 填自己的 OpenAI 兼容接口 key（OpenAI / DeepSeek / GLM / SCNet 等），
   用视觉模型识别，准确率最高。

引擎顺序可在设置里调整，也可以只留 `tesseract` 实现完全离线。

## 翻译：三级服务自动切换

1. **Google 免费端点**（默认，无需 key，长文本自动分段）
2. **MyMemory 免费 API**（无需 key；匿名额度按 IP 计算，共享网络下容易用完，
   在设置里填邮箱可提额）
3. **AI 翻译**（用你自己的 OpenAI 兼容 key）

> v0.1 默认用 MyMemory，实测在共享 IP 下额度很快耗尽导致翻译失败，
> v0.2 起改为 Google 免费端点优先、其余自动兜底。

## 设置

托盘右键 →「设置」：热键（区域/全屏）、保存目录、图片格式、OCR 引擎顺序、
ocr.space key、OCR 语言、翻译首选服务、目标语言、MyMemory 邮箱、
AI 接口地址/模型/key、开机自启。保存即生效（热键会立即重新注册）。
设置窗口里还有「测试翻译」按钮。配置存 `sniprelay.ini`（exe 同目录，
不可写时自动改存 `%AppData%\SnipRelay\`），也可直接编辑该文件。

## 隐私

截图、钉图、保存、复制都在本机完成。**只有你主动点 OCR / 翻译时**，
图片或文字才会发送到所选服务：Tesseract / Windows OCR 在本机识别不发送；
ocr.space / Google / MyMemory / AI 会收到相应图片或文字。
API key 只保存在本机 ini 文件里，不硬编码、不上传到本项目。

## FAQ

**OCR 提示没有语言包怎么办？**
这是 Windows 内置 OCR 的提示。便携 zip 版自带 Tesseract 离线引擎，
默认排在第一位，不需要装语言包——先确认你用的是 zip 版且 `tesseract`
文件夹和 exe 同目录。想用 Windows OCR 的话：Windows 设置 → 时间和语言 →
语言和区域 → 添加语言（中文（简体）/ English），安装时勾选「光学字符识别」。

**热键没反应？**
可能被其他软件占用（程序会弹窗提示）。托盘右键 → 设置，换一个组合键，
格式如 `Ctrl+Shift+A`、`Alt+F1`、`Ctrl+Alt+S`。

**翻译失败？**
免费端点可能被限流，程序会自动切换到下一级；全部失败时窗口会列出每级原因。
填一个 AI key 可作最终兜底。

**OCR 识别不准？**
尽量框紧文字区域、避免包含复杂背景；小字程序会自动放大。
手写体/艺术字建议用 AI 视觉引擎。

**杀毒软件报毒？**
exe 未做代码签名（签名证书收费），SmartScreen 可能提示「未知发布者」，
点「更多信息 → 仍要运行」。源码完全公开，可自行编译核对。

## 从源码构建 Build from source

GitHub Actions（`windows-latest`）用 .NET Framework 的 `csc.exe` 编译，
无项目文件。Windows OCR 按 ShareX 路线尝试引用
Microsoft.Windows.SDK.Contracts NuGet 包的 `Windows.winmd` 编译期调用
（`/define:WINRT_OCR`），编译失败自动降级反射路径，不卡发布。
CI 还会下载 UB-Mannheim Tesseract 构建 + tessdata_fast 中英数据打包便携 zip，
并用打包引擎识别测试图自测。图标由 `tools/make_icon.py` 生成并嵌入 exe。

```
csc /target:winexe /optimize+ /out:sniprelay.exe /win32icon:sniprelay.ico ^
  /reference:System.dll /reference:System.Core.dll ^
  /reference:System.Drawing.dll /reference:System.Windows.Forms.dll ^
  /reference:System.Web.Extensions.dll ^
  Program.cs Services.cs SettingsForm.cs AssemblyInfo.cs
```

## 已知限制

- 仅 Windows。Tesseract 离线 OCR 需用便携 zip 版；单 exe 版的 Windows OCR 需 Win10+ 及语言包，没有时自动走 ocr.space / AI。
- 暂无标注绘画、滚动长截图。
- 免费翻译/OCR 端点有各自的限流政策，不保证长期可用；AI key 兜底最稳。
- exe 未代码签名。

## 致谢 / 参考

便携 zip 集成了 [Tesseract OCR](https://github.com/tesseract-ocr/tesseract)
（Apache-2.0，UB-Mannheim 构建）与 tessdata_fast 语言数据，许可见 `LICENSES.md`。
功能组合与做法参考了以下开源项目（只学习方法，未复制代码）：

- [ShareX](https://github.com/ShareX/ShareX) — Windows 内置 OCR + 语言选择 + 放大倍数、热键系统
- [Flameshot](https://github.com/flameshot-org/flameshot) — 截图工具条与钉图交互
- [PinShot](https://github.com/AFK-surf/pinshot) — 钉图 OCR/翻译、Google 免费端点与自备 AI key 的翻译方案

## License

MIT
## v0.4 更新

- **OCR 提速**：截图后后台预识别（点 OCR/翻译直接出结果）、Tesseract 与 Windows OCR 并行竞速取先完成者、灰度+对比度快速预处理、仅小图放大、`--oem 1` LSTM、结果显示耗时。
- **截图上选字**：OCR 词级坐标（Tesseract TSV）在截图/钉图上叠加词框，拖选高亮、Ctrl+A 全选、Ctrl+C 复制选中文字（Live Text 式）。
- **翻译两种显示**：原位替换（译文按行坐标盖在截图文字上，采样背景色、字号自适应，可保存/复制/钉住，原文/译文一键切换，钉图按 T）或只显示译文。只翻译文字行：纯数字/符号/图标区域/低置信度行自动跳过，逐行对齐、批量请求。
- **OCR 更准**：预处理、置信度过滤、中文字符间空格合并等后处理。
- **UI 重设计**：深色/浅色主题跟随系统（设置可改）、圆角图标工具条、Segoe MDL2 图标、设置分组、结果窗口排版优化、钉图主题边框。
