# GameTextLab v1

> Windows 本地游戏文本提取、翻译、回写与引擎适配工具  
> 对外大版本：**v1**  
> 文档更新：2026-12-30  
> 下载：[GitHub Releases v1](https://github.com/YouthML/GameTextLab/releases/tag/v1)

GameTextLab v1 是一个单文件 C# WinForms 工具，用于查找本地游戏中的可译文本、导出带编号 TXT、手动翻译或本地机翻、校验导入，并把译文另存到副本、XP3 或适配后的游戏程序中；对只读的 ScriptMagic ISF 等格式可另存译文 TXT。程序默认不启动游戏，也不覆盖原始文件。

---

## 1. 项目简介

- **定位**：本地游戏的文本提取、翻译、校验与副本回写工具，重点处理日文 Galgame / 剧情文本资源。
- **形态**：单文件 C# WinForms 程序，无需安装程序，不依赖 Visual Studio 或 NuGet。
- **输入**：游戏目录、游戏 EXE、`.xp3`、`.ks`、`.snr`、ScriptMagic `Isf` 剧本包（无扩展名）、`.txt` / `.json` / `.tsv`、带编号 TXT、SAS5 逐行项目、`.sec5`（转交 SAS5Tool）。
- **输出**：带编号译文 TXT、完整副本、XP3 / 差异包、RK1 / ISF 适配副本、ScriptMagic ISF 译文 TXT、引擎 `additional.xp3` 和字体补丁版 EXE。
- **机翻**：可选本地模型 `Hy-MT3-1.8B-Q4_K_M.gguf`，通过 `llama-server` 调用；支持 Vulkan GPU 与 CPU。
- **安全策略**：编号校验、控制符校验、编码校验、容量检查、版本匹配、回读校验；输出总是使用新文件或新目录。
- **配套工具**：`SAS5Tool`（SAS5/SEC5 文本工具）和 `LocaleEmulator`（日区启动辅助）。

---

## 2. 快速开始

### 2.1 通用流程

```text
游戏文件 / 目录 / XP3
        │
        ▼
   扫描并提取带编号文本
        │
        ▼
   导出 TXT → 手动翻译或本地机翻 → 导入译文
        │
        ▼
   预览 / 检查 → 选择输出方式
```

1. 启动 v1 发布主程序。
2. 拖入游戏目录、游戏 EXE、`.xp3`、`.ks`、`.snr`，或 ScriptMagic `Isf` 文件，或点击 `目录找文本` / `选 EXE/文件`。
3. 默认只显示含日文假名的片段；勾选 `包含纯汉字（易误报）` 后重新扫描可查看纯汉字内容。
4. 点击 `2 导出 TXT`，得到 `编号<TAB>原文` 形式的 UTF-8 文本。
5. 翻译 TXT：只改 Tab 后面的译文，不要改编号。也可以点击 `本地机翻` 或直接拖入已有译文 TXT。
6. 点击 `3 导入译文` 或把 TXT 拖入窗口。程序会检查编号、重复项、控制符和编码。
7. 确认预览后，按资源类型选择输出方式（见 2.2）。

### 2.2 输出方式

| 资源类型 | 按钮 | 结果 |
| --- | --- | --- |
| XP3 | `4 存 XP3` | 生成完整 XP3 或差异包（取决于调用路径） |
| EXE 内嵌 XP3 | `4 存副本` | 生成包含 EXE 与连续 XP3 补丁的副本 |
| RK1 / ISF | `4 中文回填` | 在已匹配版本前提下生成中文副本 |
| ScriptMagic ISF（如《私に今夜☆会いに来て》的 `Isf`） | `另存译文` | 解密提取约 1.3 万条台词/选项；只读，不改游戏脚本 |
| 二进制候选 | `4 等长副本` | 按原字节长度替换，风险最高 |
| 普通明文 | `4 生成副本` | 按原编码生成文本副本 |

> 每次输出都应使用新文件名或新目录，并保留原始游戏文件和原始译文。

---

## 3. 功能说明

### 3.1 游戏查找与扫描

- 点击 `目录找文本` 选择游戏根目录，或点击 `选 EXE/文件` 选择启动程序；也可以把文件夹/EXE 拖入窗口，或按 `Ctrl+V` 粘贴路径。
- 程序只读扫描，不运行游戏，从所选目录或 EXE 所在目录向下查找。
- 多个候选会列出引擎线索和资源类型，按匹配程度排序后供选择。
- 默认筛选含日文假名的片段；纯汉字内容需要勾选 `包含纯汉字（易误报）` 后重新扫描。
- 扫描支持进度提示、停止和分页；扫描上限、跳过目录和候选预算可避免误扫大量无关文件。
- 可直接拖入单个文件复查，也可以在找不到资源时选择具体文件。

### 3.2 文本提取与译文导入

- 导出格式为 UTF-8 带编号 TXT，每行由编号、Tab、原文组成。
- 支持 JSON 字符串值、TXT 行、TSV 单元格、KS 标签文本、SNR 对白、ScriptMagic ISF 台词和普通明文片段。
- 导入时按编号匹配；支持 Tab、普通空格、全角空格和分隔符丢失，行内编号会提示复核。
- 重复编号、多个编号、错误原包、空译文、控制符变化会拒绝。
- 可先扫描原包再导入，也可直接拖入带编号 TXT，由程序按编号指纹寻找同目录 XP3。
- 在预览中确认译文与位置后再执行回写；程序会校验编码和写入结果。

### 3.3 本地机翻

- 使用本地模型和 `llama-server`，不依赖外部翻译网站。
- GPU 加速默认勾选，使用 Vulkan0；同时提供 CPU 回退和低内存模式。GPU 加载失败时关闭 GPU 加速即可切换 CPU。
- `翻译不跳过` 会尽量处理全部条目，异常项保留原文并写入 `review.tsv`；未勾选时会跳过超长或异常片段。
- 翻译输出保存为 `.GPU机翻.txt` 或 `.CPU机翻.txt`。
- 模型和运行组件优先从主程序同目录查找；同目录找不到时再查找上级目录（兼容旧的 `GameTextLab/` 子目录布局）：

```text
发布目录/
├─ GameTextLab.exe
├─ Hy-MT3-1.8B-Q4_K_M.gguf        # 模型单独下载
├─ runtime/llama-server.exe       # CPU
└─ vulkan/llama-server.exe        # Vulkan GPU
```

- GitHub 仓库的普通 Git 不包含约 1.35 GB 的模型文件；模型作为 [v1 Release](https://github.com/YouthML/GameTextLab/releases/tag/v1) 独立附件提供，下载方式见 [模型下载说明.txt](模型下载说明.txt)。发布页只维护 `GameTextLab.exe`、`GameTextLab-v1-patch.zip` 及校验文件，不再重复上传完整便携包；runtime、vulkan、SAS5Tool、LocaleEmulator 等仍在仓库 `main` 中。模型需与 `GameTextLab.exe` 放在同一目录。
- 仓库中的 `自行下载的翻译模型.gguf` 是 0 字节占位文件，不能用于翻译。
- 模型或运行组件缺失时，`本地机翻` 会报错；其它提取、导入和回写功能仍可使用。

### 3.4 TXT 换字、防乱码与原生中文

- 顶部 `防乱码替换` 默认开启，可随时关闭；控制是否对目标编码不支持的字符做兼容替换。
- 取消 `防乱码替换` 后，程序会严格校验目标编码；编码失败会停止并提示，不会在后台自动换字。
- `TXT 换字` 可独立处理普通 TXT：选择源编码和目标字符集，输出译文与 `.换字.txt` 清单。
- 日文 Shift-JIS（CP932）目标下，字符优先使用相似字，其次使用拼音，最后使用 `U+码位`。
- 顶部 `原生中文` 保持完整 Unicode 中文，不做相似字、拼音或 `U+码位` 替换。
- 勾选 `原生中文` 时会自动关闭 `防乱码替换`；该选项只用于独立 XP3 项目。
- 状态栏会显示 `防乱码替换：开/关` 和 `原生中文：开` 状态。
- `防乱码检查` 会核对目标编码、字段容量、控制符、字体/字形；在原生中文模式下会改为说明 UTF-16LE / 引擎中文化方案。

| 维度 | 防乱码替换 | 原生中文 |
| --- | --- | --- |
| 默认 | 开启 | 关闭 |
| 目标 | 目标编码无法表示简体字时做兼容替换 | 保留完整 Unicode 中文 |
| 行为 | 相似字 → 拼音 → `U+码位` | 不替换；配合引擎中文化生成 UTF-16LE 覆盖包 |
| 用途 | 旧编码副本的兼容显示 | 匹配引擎的原生中文补丁 |
| 普通存 XP3 | 可用 | 被引导到“引擎中文化” |

“防乱码替换”是兼容回退，不等同于真正写入简体字。

### 3.5 XP3、内嵌 XP3 与脚本

- XP3 支持链式多段索引、zlib 压缩索引和原始索引。
- 默认完整回写保留原包全部资源；底层 `Project.Save(path, true)` 也可生成只含改动脚本的差异包。
- 内嵌 XP3 会按来源保留 EXE 和连续 `patch.xp3`、`patch2.xp3`……并以合并结果处理。
- 可提取 `.ks`、`.snr`、`.json`、`.txt`、`.tsv` 文本；完整回写不限于文本资源。
- 控制符、脚本指令、编码、XP3 索引和数据校验都会在写入前或回读时验证。

PuppetEngine SNR 规则：

- 提取 `【角色】` 后的对白正文；允许 `(语音编号)` 前缀，但不提取编号本身。
- 提取以全角空格 `U+3000` 开头的旁白。
- 提取 `選択肢登録(...)` 的第三个字符串参数（选项文字）。
- `//` 注释、命令、标签、说话人前缀和音频编号不会当作译文。

### 3.6 ISF 与 RK1 中文回填

- ISF 回填面向 Cat Girl Alliance 美版：校验原始 `Koneko_US.exe` 与 ISF，调整副本的语言、代码页和字体，并回读校验。
- RK1 回填面向已知结构的日文脚本：按 GBK 编码回填，检查每条容量、控制符和字体设置。
- 两种专用回填都要求程序版本和原始脚本内容匹配；不匹配时只处理译文 TXT，不会套用另一版本的程序改动。
- 输出为独立副本，不复制存档，不覆盖原游戏或原 ISF/RK1 数据。
- 写入前可由 `防乱码检查` 核对程序版本、目标编码、字段容量、控制符和宋体字形。

#### 3.6.1 ScriptMagic ISF（只读提取）

- 支持《私に今夜☆会いに来て》这类 ScriptMagic 剧本包：文件头为 `20 01`，索引为 12 字节文件名 + 4 字节偏移，脚本版本字为 `0x9795`。
- 程序逐脚本解密并解析 `0x2B` 文本指令。平假名及部分片假名使用游戏自带的单字节表，汉字、带浊音/小写片假名按 CP932 解析，`0x02`/`0x03` 作为「、」「。」处理。
- 已实测的样本包含 17 个脚本，共提取 13,305 条台词、旁白和选项，可正常导出 TXT、本地机翻、导入译文和另存译文。
- 该格式按只读资源处理：不重打包 `Isf`，不修改游戏 EXE，也不自动做中文显示修改。需要游戏内汉化时，应另做引擎/字体适配。

### 3.7 SAS5 / SEC5

- 拖入游戏 EXE 后，如果同目录或子目录检测到 `.sec5`，程序自动选择体积最大的 SEC5，启动随附 SAS5Tool，并传入 `--auto-extract` 和 SEC5 路径。
- 直接拖入单个 `.sec5` 也会打开 SAS5Tool。
- SAS5 的提取、翻译、校验和回写在该工具窗口内完成；GameTextLab 本身不解析或覆写 SEC5 内容。
- SAS5Tool 查找顺序：
  1. 环境变量 `GAMETEXTLAB_SAS5_TOOL` 指向的可执行文件；
  2. 主程序同级 `SAS5Tool\SAS5文本工具.exe`；
  3. 主程序同级 `SAS5文本工具\SAS5文本工具.exe`。
- 需要保留完整的 `SAS5Tool` 文件夹；工具自带 64 位 Python/Tkinter runtime，目标环境为 64 位 Windows 10/11。
- SAS5 逐行项目：拖入包含 `ja.lines.txt` 的目录、`project.json` 或 `ja.lines.txt`，已有 `zh.lines.txt` 会自动载入；第 4 步另存无编号 UTF-8 逐行稿，不覆盖项目文件。

### 3.8 引擎中文化

这是 v1 新增的可选引擎适配流程，面向能读取 UTF-16LE 脚本的 PuppetEngine / KiriKiri2 游戏：

1. 在独立 XP3 项目中拖入原始 `data*.xp3`，勾选 `原生中文`。
2. 导入译文或本地机翻，保留完整 Unicode 中文。
3. 点击 `引擎中文化`，程序自动识别游戏目录中带已知字体字符集模式的主程序。
4. 生成独立补丁文件夹：

```text
引擎中文化_<主程序名>/
├─ additional.xp3          # 覆盖原脚本，UTF-16LE + BOM
├─ <主程序名>_chs.exe       # 字体字符集补丁后的 EXE
└─ 引擎中文化说明.txt
```

5. 把 `additional.xp3` 和 `*_chs.exe` 复制到游戏目录，备份已有 `additional.xp3`，再运行 `*_chs.exe`。

实现要点：

- `additional.xp3` 读取当前 `data*.xp3` 与同目录 `core.xp3` 中的 `.tjs/.ini/.snr/.ks`，按 basename 扁平化打包。
- 非空文本转为 UTF-16LE + BOM，零字节文件保持为空；应用当前译文。
- TJS 字体 `"ＭＳ ゴシック"` 替换为 `"SimHei"`。
- EXE 只修改两处 `LOGFONT.lfCharSet`：日文字符集 128（0x80）改为简体中文字符集 134（0x86）；工具按模式匹配，找不到或出现多次就拒绝。
- 原游戏的 `startup.tjs` 原本会加载 `additional.xp3`，因此通过覆盖包生效。
- 不修改原始 XP3 或 EXE；生成后回读覆盖包和中文版 EXE 做校验。
- 这不是通用引擎插件：只支持匹配的 TJS 引擎、可识别 UTF-16LE BOM 脚本且会自动加载 `additional.xp3` 的游戏。
- 输出位置建议选择游戏目录或 D: 盘等可写位置。若桌面、文档等位置被 Windows 安全中心“受控文件夹访问”或杀毒软件阻止，程序会自动改用游戏目录、程序目录或用户临时目录等可写位置继续生成，并显示新的输出路径；只有全部位置都不可写时才提示重新选择，不会异常退出。

### 3.9 日区快捷方式

- 顶部 `日区快捷方式` 可为 32 位游戏 EXE 生成 `游戏名 - 日区启动.lnk`。
- 使用随附 LocaleEmulator 的日语普通权限配置；已有快捷方式不会被覆盖。
- 移动游戏或工具后需要重新生成快捷方式。
- GBK 汉化副本应直接启动，不要套用日区快捷方式。

---

## 4. 支持的资源格式

| 资源 | 识别/提取 | 回写/输出 | 备注 |
| --- | --- | --- | --- |
| XP3（`.xp3`） | 链式多段索引、zlib/原始索引 | 完整回写、底层差异包 | 保留全部资源；扫描文本脚本 |
| EXE 内嵌 XP3 | 内嵌资源及连续 `patch.xp3` | 新 EXE + XP3 副本 | 只在匹配场景生成 |
| `.snr` | 对白、旁白、选项 | 通过 XP3 回写 | PuppetEngine 启发式提取 |
| `.ks` | 跳过标签/注释/iscript，提取可见文本 | XP3/文本副本 | 控制符变化会检查 |
| JSON | 字符串值（不提取键名） | JSON 序列化 | 注意非对白变量 |
| TXT/TSV/普通明文 | 行或单元格 | 文本副本 | 未知语法无法自动校验 |
| RK1 | 脚本、正文、人名、标题 | 匹配版本时可中文回填 | 否则只支持译文 TXT |
| ISF | Cat Girl Alliance 英文剧情包 | 匹配版本时可中文回填 | 否则只支持译文 TXT |
| ScriptMagic ISF | 解密剧本、提取台词/旁白/选项 | 另存译文 TXT | 如《私に今夜☆会いに来て》的 `Isf`；只读，不改游戏 |
| EXE/DLL/未知二进制 | 可打印文本候选 | 等长字节替换 | 可能破坏签名或程序 |
| SAS5/SEC5 | 定位 `.sec5` | 由 SAS5Tool 处理 | GameTextLab 本身不解析 SEC5 |
| SAS5 逐行项目 | `ja.lines.txt` / `zh.lines.txt` / `project.json` | 另存无编号逐行稿 | 不覆盖项目文件 |

---

## 5. 界面说明

### 5.1 顶部

- `日区快捷方式`：创建 LocaleEmulator 日区启动快捷方式。
- `TXT 换字`：转换 TXT 源编码/目标字符集。
- `防乱码替换`：控制是否用相似字/拼音/`U+码位` 做兼容替换。
- `翻译不跳过`：本地机翻时保留编号并尽量处理全部条目。
- `原生中文`：只对独立 XP3 启用；与“引擎中文化”配套。
- `引擎中文化`：生成覆盖包和字体字符集修正的 EXE。
- 编码模式：自动、UTF-8、Shift-JIS、UTF-16 LE、UTF-16 BE；另有纯汉字筛选。
- 本地机翻：`GPU 加速`、`低内存机翻`。
- 翻页：上一页/下一页及页码提示。

### 5.2 功能栏与列表

功能栏包括：`目录找文本`、`选 EXE/文件`、`2 导出 TXT`、`本地机翻`、`停止机翻`、`3 导入译文`、第 4 步按钮、`跳过详情`、`防乱码检查`。

列表列包括：编号、来源/位置、编码、原文、译文预览。状态栏显示任务、文件概况、跳过项和当前模式状态。

---

## 6. 项目结构

发布目录包含：

```text
发布目录/
├─ GameTextLab.exe
├─ README.md
├─ Source/GameTextLab-v1.cs
├─ QA/jis.tsv
├─ SAS5Tool/
│  ├─ SAS5文本工具.exe
│  ├─ sas5_tool.py / sas5_gui.py
│  ├─ runtime/
│  └─ 使用说明.txt
├─ LocaleEmulator/          # 日区启动辅助
├─ runtime/                 # CPU 翻译运行时
├─ vulkan/                  # Vulkan GPU 翻译运行时
├─ licenses/                # 第三方许可文本
├─ Hy-MT3-README_CN.md
├─ 模型下载说明.txt
├─ 使用说明.txt
├─ 第三方组件与许可.txt
├─ SHA256SUMS.txt
├─ 启动 GameTextLab.bat
└─ Hy-MT3-1.8B-Q4_K_M.gguf  # 单独下载，约 1.26 GB
```

说明：

- `SAS5Tool` 是独立便携工具，需要完整保留其 `runtime` 文件夹。
- `QA\jis.tsv` 是主程序嵌入的换字映射源；发布包不包含测试程序和历史测试数据。
- 发布包直接平铺在同一个目录：主程序、模型（单独下载后）、`runtime`、`vulkan`、`SAS5Tool`、`LocaleEmulator`、`Source`、`QA` 和文档都在同一级。
- 翻译模型、Vulkan GPU 运行时和 CPU 运行时都应保留；缺少模型时只有本地机翻不可用。

---

## 7. 源码与构建

### 7.1 源码形态

- 主程序为单个 C# 源文件，使用 WinForms，按职责分为若干类。
- 没有 `.sln`、`.csproj` 或 NuGet 依赖。
- 主要类型：

| 类型 | 作用 |
| --- | --- |
| `Row` / `Doc` | 可译文本和文档模型 |
| `Project` | 扫描、解析、提取、导入、回写、XP3 与引擎中文化 |
| `FileSearch` / `GameScan` | 输入路径识别、目录检索、引擎线索与候选排序 |
| `Sas5Bridge` | SAS5Tool 路径定位、参数构造与启动 |
| `Lab` | WinForms 界面、工作线程、弹窗与表格 |

### 7.2 编译

环境：Windows、.NET Framework 4.x 的 64 位 `csc.exe`。

```bat
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

%CSC% /nologo /target:winexe /out:GameTextLab-v1.exe ^
  /r:System.Windows.Forms.dll ^
  /r:System.Drawing.dll ^
  /r:System.Web.Extensions.dll ^
  /r:System.Net.Http.dll ^
  /r:System.Core.dll ^
  /r:System.Xml.dll ^
  /r:Microsoft.CSharp.dll ^
  /resource:QA\jis.tsv,jis.tsv ^
  <当前源码文件>.cs
```

说明：

- 将 `<当前源码文件>.cs` 替换为项目当前的 C# 源码文件名。
- `jis.tsv` 的嵌入资源名必须是 `jis.tsv`，否则运行时无法加载换字映射。
- 主入口位于 `Lab` 类；发布前应确认程序标题、内核信息和 SAS5Tool 路径均可用。
- 源码中的 `Project` 负责所有资源的统一读取与回写，`Lab` 只处理界面和调度。

### 7.3 编译测试程序

测试程序与主程序共用同一份源码，通过 `/main:<测试类>` 切换入口，例如：

```bat
%CSC% /nologo /target:exe /main:EngineChineseQa ^
  /out:EngineChineseQa.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /r:System.Web.Extensions.dll /r:System.Net.Http.dll ^
  /r:System.Core.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll ^
  /resource:jis.tsv,jis.tsv ^
  <当前源码文件>.cs EngineChineseQa.cs
```

---

## 8. 测试

### 8.1 测试程序

| 测试 | 覆盖内容 |
| --- | --- |
| `EngineChineseQa.cs` | 原生中文导入、引擎 EXE 模式识别、字体补丁、`additional.xp3` 结构/编码/内容 |
| `AdaptOptionQa.cs` | 防乱码开关、严格编码校验、原生中文与防乱码互斥、界面控件和布局 |
| `SnrXp3Qa.cs` | 链式 XP3 索引、SNR 提取、导出/导入/完整回写 |
| `GdtIsfQa.cs` | ScriptMagic ISF 识别、逐脚本解密、单字节假名/CP932 混排、截图整句对照、导出/导入、目录扫描与只读保护 |
| `Sas5DropQa.cs` | 拖入 EXE/目录时 SEC5 选择、SAS5 参数与启动 |
| `Sas5LayoutQa.cs` | SAS5Tool 启动冒烟检查 |

当前已验证通过的测试：

```text
EngineChineseQa: PASS
AdaptOptionQa:    PASS
SnrXp3Qa:         PASS
GdtIsfQa:         PASS
```

`EngineChineseQa` 的主要验证结果：

```text
YG2_chs.exe 与 GPT 参考汉化版逐字节一致
additional.xp3：170 个文件，与参考包文件名集合一致
31 个 TJS + 25 个 INI 与参考一致（System.ini 署名除外）
野外学習1 additional.xp3：118 个文件（31 core + 87 data）
YAG.exe：仅 7 个字节变化
```

### 8.2 测试数据

- 集成测试需要测试者合法拥有的原版游戏数据和参考覆盖包；这些游戏数据不随项目分发。
- 测试源码中的路径为开发环境参数；迁移环境时请按实际素材位置调整。
- 自动化测试是文件级和字节级验证，不会自动启动游戏画面；最终显示效果仍应人工确认。

---

## 9. 已知限制与注意事项

1. **必须保留原始文件**。EXE 补丁、内嵌 XP3、RK1/ISF 回填和二进制等长替换都可能破坏签名或程序，先备份再在副本上测试。
2. **引擎中文化只适用于匹配的 PuppetEngine / KiriKiri2 引擎**，且要求引擎能读取 UTF-16LE BOM 脚本并会自动加载 `additional.xp3`；未知或已汉化的 EXE 不会被强行修补。
3. **已有 `additional.xp3` 必须先备份**。若目标游戏目录已有其它汉化覆盖包，加入新 `additional.xp3` 前应保留备份。
4. **原生中文导入后普通存 XP3 会被拒绝**，这是为了避免 CP932 编码丢字；应使用“引擎中文化”，或关闭原生中文后重新导入。
5. **ISF / RK1 回填依赖版本匹配**。版本不匹配时只处理 TXT，不修改游戏。
6. **SNR/KS 提取是启发式规则**，不会识别图形文字、硬编码界面字符串或全部引擎语法。
7. **本地机翻依赖外部模型和 llama-server**；模型、Vulkan/CPU 组件缺失时无法运行。GPU 失败可改用 CPU。
8. **字体和引擎各自有其限制**。`SimHei` / `GB2312_CHARSET(134)` 是字体设置，不等于文件编码转换；系统地区设置、字体替换和渲染兼容仍需游戏内验证。
9. **SAS5Tool 需要完整文件夹**，不能只复制单个启动器；它依赖自带的 64 位 Python/Tkinter runtime。
10. **游戏白屏/渲染问题不在本工具范围内**。与 d3d9/dgVoodoo、Locale Emulator 或显卡兼容相关的问题需要单独排查。
11. **仅处理你有权修改的本地文件**；第三方模型、第三方工具和游戏资源遵循各自许可。
12. **ScriptMagic ISF 为只读提取**。当前可按原游戏字符表提取日文台词/选项并另存译文，不支持把译文写回 `Isf` 或直接生成中文游戏。

---

## 10. 常见问题

### Q1：v1 需要安装吗？

不需要。运行 v1 发布主程序即可。使用 SAS5 时需要保留同级的 `SAS5Tool` 文件夹；使用本地机翻时需要保留同级的模型、`runtime` 和 `vulkan`。

### Q2：为什么不能简单把 `.snr` 从 CP932 转成 UTF-8？

因为旧引擎仍会按 CP932 读取脚本，字体和字符集也未必支持简体中文。GameTextLab 通过 `additional.xp3` 提供带 BOM 的 UTF-16LE 脚本，并修补 EXE 的字体字符集，而不是仅做文件转码。

### Q3：为什么“原生中文”导入后普通“存 XP3”被拒绝？

原生中文保留完整 Unicode 汉字，按原 CP932 写回会丢字或乱码。程序会引导使用“引擎中文化”生成 `additional.xp3` 和 `_chs.exe`；如果只是要普通 XP3 回写，应关闭原生中文后重新导入译文。

### Q4：为什么拖入 EXE 后打开了 SAS5 工具？

这表示在 EXE 同目录或子目录检测到 `.sec5`，按设计自动转交 SAS5Tool。SAS5 的实际文本操作在该工具中完成。

### Q5：游戏目录里已经有 `additional.xp3` 怎么办？

先备份原文件，再加入新生成的 `additional.xp3` 和 `_chs.exe`。若目标游戏已安装其它汉化覆盖包，请特别保留备份。

### Q6：这工具能用于所有游戏引擎吗？

不能。XP3/KS/SNR/明文/ISF/RK1 等已有各自处理路径，但“引擎中文化”只针对已匹配模式、会加载 `additional.xp3`、能读 UTF-16LE BOM 脚本的 PuppetEngine / KiriKiri2 引擎。其它引擎需要单独适配。

---

## 11. 术语表

| 术语 | 含义 |
| --- | --- |
| XP3 | KiriKiri 常用资源打包格式 |
| CP932 / Shift-JIS | Windows 日文代码页，日文原版 SNR 通常使用该编码 |
| UTF-16LE + BOM | Unicode 小端加 `FF FE` 字节序标记 |
| TJS | KiriKiri 脚本语言；KiriKiri 2 可识别 UTF-16LE 脚本 |
| SNR | PuppetEngine 剧情脚本格式 |
| KS | KiriKiri 文本脚本格式 |
| `additional.xp3` | 启动脚本可自动加载的覆盖资源包 |
| `LOGFONT.lfCharSet` | Windows GDI 字体字符集字段，不是文本编码 |
| `SHIFTJIS_CHARSET` / `GB2312_CHARSET` | 日文/简体中文字体字符集，值 128 / 134 |
| SAS5 / SEC5 | 由 SAS5Tool 处理的另一类游戏资源容器 |
| RK1 | 旧式压缩脚本资源格式，支持中文副本回填 |
| ISF | Cat Girl Alliance 等游戏的剧情脚本包格式 |
| ScriptMagic ISF | 本文支持的 `20 01` + `.ISF` 索引剧本包（版本字 `0x9795`），如《私に今夜☆会いに来て》的 `Isf` |

---

## 12. 相关文档

- [SAS5Tool/使用说明.txt](SAS5Tool/使用说明.txt)：SAS5 文本工具的独立使用说明。
- [QA/jis.tsv](QA/jis.tsv)：程序嵌入的换字映射源。

> 本文档面向对外发布的 GameTextLab v1，不记录内部构建编号。
