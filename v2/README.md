# DP.LabelInspection V2（WPF 重构版）

独立于 V1 的一套标签检测实现：划区/自动分区、识别 + 打印质量评分、下发数据自动绑定校验。设计说明见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)，全部质量检测手段见 [docs/quality-methods.md](docs/quality-methods.md)。

## 运行

有两个界面程序，可以并存：

- **标签检测 Studio**（`DP.LabelInspection.V2.Studio`，新版界面）：工作台、字库制作、良品模型 · 标定 · 评级、节点配置四个页面，界面全部来自可复用的 `Wpf.Workbench` / `Wpf.Controls` 库。
- 旧工作台（`DP.LabelInspection.V2.Wpf`）：保留不动，便于对照。

```powershell
cd v2
dotnet build DP.LabelInspection.V2.sln -c Release
dotnet run --project src/DP.LabelInspection.V2.Studio -c Release      # 新版 Studio
dotnet run --project src/DP.LabelInspection.V2.Wpf -c Release         # 旧工作台
dotnet test tests/DP.LabelInspection.V2.Tests

# 发布成一个文件夹，拷到其它电脑直接运行（需要目标机装 .NET 8 桌面运行时；加 --self-contained true 则不需要）
dotnet publish src/DP.LabelInspection.V2.Studio -c Release -r win-x64 --self-contained false -o publish/Studio
# 从 Linux 交叉打包时加 -p:EnableWindowsTargeting=true
dotnet publish src/DP.LabelInspection.V2.Studio -c Release -r win-x64 --self-contained true -o publish/Studio-selfcontained
```

飞桨模型放到程序目录的 `models/`（`rec.onnx`、`dict.txt`，可选 `det.onnx`），或设置环境变量 `DP_LABEL_REC_MODEL` / `DP_LABEL_REC_DICT` / `DP_LABEL_DET_MODEL`，也可以在“设置”页手动加载。没有模型时，读码与质量评分照常可用，字符区域会明确报“引擎不可用”。

## Studio 用法

顶栏按建配方的顺序排页面：工作台（Ctrl+1）→ 字库制作（Ctrl+2）→ 良品 · 标定 · 评级（Ctrl+3）→ 复核（Ctrl+4，角标为待复核数），分隔线后是节点配置（Ctrl+5）。切页不丢状态；除节点配置外都编辑同一份“工作台配方”。顶栏右侧显示配方名（黄点 = 有未保存改动）、“保存”（Ctrl+S）和“配方 ▾”菜单（向导 / 新建 Ctrl+N / 打开 Ctrl+Shift+O / 另存为 Ctrl+Shift+S）；“?”或 F1 显示全部快捷键。

界面约定：每页顶部一行说明这一页做什么、按什么顺序做；设置按“常用 / 高级”分组，分组可折叠，折叠时标题右侧显示当前设置摘要；表单标签统一对齐，说明文字在输入框下方。

0. **新建配方向导**（顶栏“配方 ▾ → 新建配方向导…”，只在 Studio 里有；做成节点后配方由外部提供）：样张 → 矫正（不矫正 / 透视 / 柱面，可预览）→ 自动分区并勾选保留、改类型 → 内容要求（不核对 / 固定内容 / 下发字段，人读文字与码自动配对）→ 用几张其他良品试运行（可同时训练整标良品模型）→ 命名保存并载入工作台，细节再到工作台调。

1. **工作台**：顶部步骤条“① 打开图像 → ② 划分区域 → ③ 检测 → ④ 保存配方”实时显示进度，点任一步直接执行。打开图像（Ctrl+O 或拖入），画区域或“自动分区”，右侧“区域 / 数据绑定 / 配方设置 / 识别引擎”四页设置，F5 检测。第二行切换人工 / 自动 / 混合模式，开关区域、自动结果、缺陷、逐字、纸面、成像图层；底部结果表可按“全部 / NG / 复核 / 成像”过滤，单击一行在图上定位，双击打开该区域设置；下方是各阶段耗时条。
   - **颜色区**：区域类型选“颜色”，框住色块或彩色字，在良品彩色图上点“采集参考颜色”；按纸面白做白平衡后用 CIEDE2000 色差比较，另查有色面积（漏印、色块变小）。颜色区可与其他区域重叠，灰度相机时报错误而不是放过。
   - **几何矫正**（配方设置 → 高级，默认关闭）：斜拍选“透视”，瓶子/管子上的标签选“柱面”（可填圆柱半径）。开启后先矫正再检测，输出尺寸按当前图固定，区域画在矫正后的图上。
   - **复核队列**（配方设置 → 高级）：判“复核”的图（可选 NG 也收）自动存进复核目录。
2. **字库制作**：左侧选字库或新建；中间“采集”选文字区域和字符身份来源（识别结果 / 固定期望值 / 手动输入），加入多张良品（或“用当前图”），自动切字配对；点字符看“字库参考 / 本次采集 / 差异”，逐字决定采用、保留或删除；“试比对”用草稿检一张图（可以是 NG 样张）；右侧“发布为 rN”生成新修订，可选让当前区域引用新版本。旧修订只读保留。
3. **良品 · 标定 · 评级**：
   - 良品模型：选“整张标签”或某个区域，加入 ≥3 张良品，训练后显示均值图和良品波动热度图，并自动做留一法自检（每张良品都应通过）；右侧可调判定倍数、最小灰度差、允许异常块、边缘容差。
   - 反射率标定：把“暗块 / 亮块”两个框拖到校准卡上，点“测量”，填标称反射率。
   - 评级阈值：按码 / 一维码 / 二维码 / 字符 / 图形分组编辑 A/B/C/D 分界，“当前值”列显示最近一次检测的实测值和等级；“影响预览”用一批图比较基线阈值与当前阈值的判定差异。
4. **节点配置**：把配方连同识别模型、字库修订、样张打成节点配置包（`.node.json`），每项资源固定修订和 SHA-256。“配置”页签就是工作台编辑器（编辑节点自己的配方副本）；“输入 / 输出”列出端口；“资源”核对每个文件；“试运行”严格按线上方式 Prepare → Execute（输入相机原图，彩色图走 `color_image` 端口）并显示每个输出端口的值；“输入 / 输出”页可开启“收集复核样本”，产线上判复核的原图与报告存到指定目录。底部显示配置摘要和是否可发布，“应用”保存配置包。

5. **复核**：逐张查看复核样本（原图 + 标记 + 原因），确认良品（F2）/ 确认不良（F3）/ 舍弃（F4），可加备注；也能打开节点的复核目录。确认过的样本组成样本库，“样本库回归”页签用工作台当前配方重跑，统计漏检、误判、仍需复核，并给出放宽评级阈值的建议（会放过确认不良的建议标红，采用前再确认）。

本机数据位置：字库 `%LOCALAPPDATA%\DP.LabelInspection.V2\glyphs`，报告 `…\reports`，复核 `…\review`，日志 `…\logs`。

## 旧工作台用法

1. 打开一张良品图。
2. 建区：在图上拖动画框（新区域类型为“自动”，运行时自动判别），或点“自动分区→人工区”一次性生成后再调整。拖动移动、拖右下角缩放、方向键微调（Shift 调尺寸、Ctrl 步长 10）、Delete 删除、Ctrl+D 复制、Ctrl+滚轮缩放。
3. 右侧“区域”页设置类型、识别/质量开关、最低等级、期望值/正则和各类型参数；图形区点“采集为参考图”；需要定位时把一个固定图案设为锚点。
4. “数据绑定”页建立绑定：目标区域留“(自动配对)”即按内容自动找区域。
5. “下发数据”页填 `字段=值` 调试，或下发到队列模拟上位机。
6. 可选的更严检测：字符区“单字字库比对”在良品上检测一次后点“从当前图采集”；固定内容的区域在“良品统计比对”里选 ≥3 张良品训练。
7. “设置”页的“自动分区”可开关纸面定位、褪色码结构识别、自动旋正（90°/180°/270°）、小角度纠偏、噪声平滑；“整标良品比对”选 ≥3 张同版式良品整图训练后，每次检测都与之比对（码与绑定内容自动排除）。
8. “设置”页可做反射率标定（框住校准卡，点“作为校准卡测量”，填标称反射率）和修改评级阈值，都随配方保存。
9. F5 检测。底部表格列出每个区域/绑定/全局发现，点击行查看该区域的质量明细；图上标出缺陷位置与自动区域。

## 极限工况基准

`tools/DP.LabelInspection.V2.Bench` 合成 37 种成像极限工况（倾斜、旋转、模糊、噪声、光照、曝光、淡墨、低分辨率、反光、出框、组合），输出读码/分区/误报/缺陷检出/各阶段耗时表，改算法后用它回归，结果见 [docs/bench.md](docs/bench.md)。

## SDK 调用

```csharp
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Engines.PaddleOcr;
using DP.LabelInspection.V2.Engines.ZXing;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;

using var rec = new PpOcrRecognizer(@"models\rec.onnx", @"models\dict.txt");
var inspector = new LabelInspector(new InspectionEngines
{
    TextRecognizer = rec,
    BarcodeReader = new ZxingBarcodeReader(),
});

var recipe = RecipeStore.Load("label-a.json");
var queue = new JobDataQueue();
queue.Enqueue(new JobData("J0001", new Dictionary<string, string> { ["PartNo"] = "AB12345" }));

GrayImage frame = GrayImage.FromInterleaved(w, h, stride, bgr, channels: 3, bgrOrder: true);
var job = queue.TryDequeue(DateTimeOffset.Now, out var expired);
InspectionReport report = await inspector.InspectAsync(new InspectionRequest(frame, recipe, job), token);
bool ok = report.IsOk;   // 只有 Pass 为 OK；Review/Fail/Error 都应拦截
```

`LabelInspector` 线程安全，可在多个相机工位共享；引擎和模型的生命周期由宿主管理。
