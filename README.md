# ComfyUI 图片元数据查看器（C# WinForms）

读取图片里的全部元数据，并把 ComfyUI 的生成信息整理成表格。
如果一个工作流有多个分支（多个 SaveImage），只显示这张图片对应的那一个分支。

## 运行

- `ComfyMetaViewer.exe`（独立版）：双击即可运行，不需要安装任何东西。
- `ComfyMetaViewer-small.exe`（精简版）：需要先安装 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows Desktop Runtime x64）。

打开图片的方式：点「打开…」、把图片拖进窗口，或者把图片拖到 exe 图标上。

## 界面

| 标签页 | 内容 |
|---|---|
| 生成参数 | 正向 / 反向提示词，以及模型、采样（seed、steps、CFG、sampler、scheduler、denoise）、尺寸、输出节点 |
| 分支节点 | 本分支的每个节点和它的全部输入；「→」表示连到另一个节点 |
| 全部元数据 | PNG 文本块、EXIF、XMP、IPTC、ICC、文件头等，可筛选 |
| 原始 JSON | prompt / workflow（完整或仅本分支），可复制、另存 |

- 双击任意单元格可查看全文（JSON 会自动格式化）；右键可复制。
- 工具栏「导出本分支」可以保存只含这个分支的 prompt 或 workflow。workflow 已清理掉指向被删节点的连线，可以拖回 ComfyUI。
- Alt+← / Alt+→ 浏览同文件夹的上一张 / 下一张，F5 重新载入，Ctrl+O 打开。
- 也能读 A1111 / Forge 的 `parameters`，以及 ComfyUI 保存的 WebP（EXIF 里的 prompt / workflow）。

## 怎么判断图片属于哪个分支

PNG 里只存了整个工作流，没有记录"这张图是哪个节点保存的"，所以程序按以下线索给每个输出节点打分：

1. **文件名**：去掉 ComfyUI 的计数后缀（`_00001_`）后，与 `filename_prefix` 的最后一段比较。`%date%` 之类的占位符按通配符处理。
2. **尺寸**：从输出节点往上游推算尺寸（Empty Latent 的宽高 × 各级放大倍数），再与图片实际尺寸比较。

3. **开关节点**：分支里如果有 Switch / Selector 一类的节点，程序会只沿当前生效的那一路回溯，判断依据有两种：
   - 开关自己的选项：`select = 2` 对应 `input2`；`boolean = true` 对应 `on_true`；`mode = "超分自定义图片"` 对应 `custom_image`（会把常见中文词换成英文后再和输入名比对）。
   - 如果选项看不出来，再用尺寸排除：哪一路推算出来的尺寸和图片对不上，就不是它。

   如果分支最终来自 LoadImage，提示词框里会说明这一点，因为原图的提示词不在这张图里。

提示词从采样器的 positive / negative 输入往上游追溯，能穿过 NegPiP、ControlNet 这类同时有正、反向输入的节点，也能读出 Primitive String 节点里的 `value`。参数表会列出分支中每个节点的全部参数，自定义节点也一样，并按模型、采样、尺寸 / 放大、输入图片、其它、输出分组。

得分最高的节点会被自动选中，并标上 ★。如果几个节点得分相同（比如图片被改过名，而且 A、B 两个底图尺寸一样），状态栏会以橙色提示，这时需要在「输出节点」下拉框里手动选择。下拉框里也可以选「全部节点」来查看整个工作流。

## 从源码编译

需要 .NET 8 SDK。用 Visual Studio 2022 打开 `ComfyMetaViewer.sln`，或者在命令行运行：

```
dotnet run --project App
# 发布独立单文件 exe：
dotnet publish App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
```

## 项目结构

- `Core/`：解析逻辑，不依赖 WinForms
  - `PngTextReader.cs`：读取 tEXt / zTXt / iTXt
  - `ImageReport.cs`：汇总全部元数据（借助 MetadataExtractor 库），识别 prompt / workflow / A1111
  - `ComfyPrompt.cs`：输出节点识别、分支回溯、尺寸推算、参数摘要
  - `WorkflowJson.cs`：按分支过滤 workflow
  - `A1111Parameters.cs`：解析 A1111 参数文本
- `App/`：WinForms 界面
- `Tests/`：控制台测试，例如 `dotnet run --project Tests -- 图片.png 110` 会断言自动识别出的输出节点是 #110
