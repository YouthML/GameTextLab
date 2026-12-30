"""Windows GUI for extracting line-oriented SAS5 text and rebuilding translations.

The tool creates a self-contained project next to the selected .sec5:

    <name>_sas5proj/
        source.sec5       untouched rebuild source
        ja.lines.txt      pure Japanese reference, one display line per TXT line
        zh.lines.txt      editable translation copy (initially identical)
        index.tsv         optional unit/speaker index
        project.json      project metadata

After translating zh.lines.txt, the same project can be rebuilt, backed up and
written back without re-reading a possibly already patched .sec5.
"""

from __future__ import annotations

import ctypes
import hashlib
import json
import os
import shutil
import sys
import time
import traceback
from datetime import datetime
from pathlib import Path

import tkinter as tk
import tkinter.font as tkfont
from tkinter import filedialog, messagebox, ttk

import sas5_tool as core


APP_NAME = "SAS5 文本工具"
PROJECT_FORMAT = "sas5-lines-project"
PROJECT_VERSION = 1
TARGET_CODEPAGE = 65001
TRANSLATION_NAME = "zh.lines.txt"
FORMATTED_NAME = "zh.formatted.txt"


class ToolError(ValueError):
    pass


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    return sha256_bytes(path.read_bytes())


def write_text_windows(path: Path, text: str):
    path.write_text(text, encoding="utf-8-sig", newline="\r\n")


def settings_file() -> Path:
    base = Path(os.environ.get("LOCALAPPDATA") or Path.home() / ".config")
    folder = base / "SAS5TextTool"
    folder.mkdir(parents=True, exist_ok=True)
    return folder / "settings.json"


def load_settings() -> dict:
    try:
        return json.loads(settings_file().read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def save_settings(values: dict):
    try:
        settings_file().write_text(
            json.dumps(values, ensure_ascii=False, indent=2), encoding="utf-8"
        )
    except OSError:
        pass


def _unique_directory(parent: Path, stem: str) -> Path:
    candidate = parent / f"{stem}_sas5proj"
    if candidate.exists():
        stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
        candidate = parent / f"{stem}_sas5proj_{stamp}"
        counter = 2
        while candidate.exists():
            candidate = parent / f"{stem}_sas5proj_{stamp}_{counter}"
            counter += 1
    candidate.mkdir(parents=False, exist_ok=False)
    return candidate


def create_project(sec5_path: Path) -> dict:
    """Extract *sec5_path* into a new self-contained translation project."""
    sec5_path = Path(sec5_path).resolve()
    if not sec5_path.is_file():
        raise ToolError(f"找不到 SEC5 文件：{sec5_path}")
    raw = sec5_path.read_bytes()
    sec5 = core.Sec5(raw)
    records = core.line_records(sec5)
    if not records:
        raise ToolError("这个 SEC5 中没有可提取的文本。")

    project_dir = _unique_directory(sec5_path.parent, sec5_path.stem)
    try:
        snapshot = project_dir / "source.sec5"
        snapshot.write_bytes(raw)
        if sha256_file(snapshot) != sha256_bytes(raw):
            raise ToolError("源文件快照校验失败，已中止。")

        ja_path = project_dir / "ja.lines.txt"
        zh_path = project_dir / TRANSLATION_NAME
        index_path = project_dir / "index.tsv"
        project_path = project_dir / "project.json"

        ja_text = core.render_lines_txt(sec5)
        write_text_windows(ja_path, ja_text)
        write_text_windows(zh_path, ja_text)  # convenient editable translation copy
        write_text_windows(index_path, core.render_line_index(sec5))

        project = {
            "format": PROJECT_FORMAT,
            "format_version": PROJECT_VERSION,
            "created_at": datetime.now().isoformat(timespec="seconds"),
            "source_name": sec5_path.name,
            "source_sha256": sha256_bytes(raw),
            "source_version": sec5.version,
            "source_codepage": sec5.codepage,
            "target_codepage": TARGET_CODEPAGE,
            "line_count": len(records),
            "target_path": str(sec5_path),
            "fixed_blank_lines": [
                number for number, record in enumerate(records, 1)
                if record["fixed_blank"]
            ],
            "files": {
                "snapshot": snapshot.name,
                "ja_lines": ja_path.name,
                "translation": zh_path.name,
                "index": index_path.name,
            },
            "ja_lines_sha256": sha256_file(ja_path),
        }
        project_path.write_text(
            json.dumps(project, ensure_ascii=False, indent=2) + "\n",
            encoding="utf-8",
        )
    except Exception:
        shutil.rmtree(project_dir, ignore_errors=True)
        raise

    return {
        "project_dir": project_dir,
        "project_path": project_path,
        "ja_path": ja_path,
        "translation_path": zh_path,
        "snapshot": snapshot,
        "index_path": index_path,
        "line_count": len(records),
        "sec5_version": sec5.version,
        "fixed_blank_lines": project["fixed_blank_lines"],
    }


def load_project(project_path: Path) -> dict:
    project_path = Path(project_path).resolve()
    try:
        project = json.loads(project_path.read_text(encoding="utf-8-sig"))
    except OSError as exc:
        raise ToolError(f"无法读取提取项目：{project_path}\n{exc}") from exc
    except ValueError as exc:
        raise ToolError(f"提取项目不是有效的 JSON：{project_path}\n{exc}") from exc
    if project.get("format") != PROJECT_FORMAT:
        raise ToolError("这不是本工具生成的提取项目。")
    if project.get("format_version") != PROJECT_VERSION:
        raise ToolError(
            f"提取项目格式版本 {project.get('format_version')} 不受支持。"
        )
    base = project_path.parent
    project["_path"] = project_path
    project["_dir"] = base
    files = project.get("files") or {}
    for key in ("snapshot", "ja_lines", "translation"):
        if key not in files:
            raise ToolError(f"提取项目缺少 {key} 文件记录。")
        project[f"_{key}"] = (base / files[key]).resolve()
    return project


def _unique_backup(target: Path) -> Path:
    stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    candidate = target.with_name(f"{target.name}.{stamp}.bak")
    counter = 2
    while candidate.exists():
        candidate = target.with_name(f"{target.name}.{stamp}_{counter}.bak")
        counter += 1
    return candidate


def apply_project(
    project_path: Path,
    translation_path: Path | None = None,
    target_path: Path | None = None,
) -> dict:
    """Validate line translation, rebuild from the snapshot, then back up and replace target."""
    project = load_project(project_path)
    project_dir = project["_dir"]
    snapshot = project["_snapshot"]
    if not snapshot.is_file():
        raise ToolError(f"找不到原始文件快照：{snapshot}")
    raw = snapshot.read_bytes()
    if sha256_bytes(raw) != project.get("source_sha256"):
        raise ToolError("原始文件快照校验失败；请重新执行提取，生成新的项目。")
    sec5 = core.Sec5(raw)
    records = core.line_records(sec5)
    line_count = len(records)
    if line_count != project.get("line_count"):
        raise ToolError(
            f"项目行数记录不一致：项目为 {project.get('line_count')} 行，"
            f"快照实际为 {line_count} 行。请重新提取。"
        )

    ja_path = project["_ja_lines"]
    if not ja_path.is_file():
        raise ToolError(f"找不到日文逐行参考：{ja_path}")
    if sha256_file(ja_path) != project.get("ja_lines_sha256"):
        raise ToolError("ja.lines.txt 被改动过；它应保持原样。请重新提取或恢复该文件。")
    ja_lines = core.read_logical_lines(ja_path)

    if translation_path is None:
        translation_path = project["_translation"]
    translation_path = Path(translation_path).resolve()
    if not translation_path.is_file():
        raise ToolError(f"找不到中文译稿：{translation_path}")
    zh_lines = core.read_logical_lines(translation_path)
    if zh_lines == ja_lines:
        raise ToolError(
            "译稿内容与日文原文完全相同，看起来还没有翻译。\n"
            "请先在 zh.lines.txt 中逐行写入译文，再执行回写。"
        )

    blocks = core.blocks_from_line_translations(sec5, ja_lines, zh_lines)
    translations = core.translations_from_blocks(sec5, blocks)
    rebuilt = sec5.rebuild(translations, TARGET_CODEPAGE)

    # Refuse to write a binary that cannot be parsed back and rebuilt identically.
    verify = core.Sec5(rebuilt)
    problems = verify.problems()
    if problems:
        raise ToolError("重建结果存在未映射地址：\n" + "\n".join(problems[:8]))
    if verify.rebuild({}) != rebuilt:
        raise ToolError("重建结果的二次回填校验失败，已中止写回。")

    overrides = core.overrides_from_blocks(sec5, blocks)
    formatted = core.render_translation_txt(
        sec5,
        project["source_name"],
        overrides=overrides,
        title=(
            "# " + project["source_name"]
            + " 中文回填母本（由逐行译稿按行号回填生成的带格式 TXT）"
        ),
    )
    formatted_path = project_dir / FORMATTED_NAME
    write_text_windows(formatted_path, formatted)

    if target_path is None:
        target_path = Path(project["target_path"])
    target_path = Path(target_path).resolve()
    if not target_path.is_file():
        raise ToolError(
            f"找不到回写目标：{target_path}\n"
            "请检查目标路径，或重新选择要更新的 .sec5 文件。"
        )
    if target_path == snapshot:
        raise ToolError("回写目标不能是项目内部的原文件快照。")

    old_hash = sha256_file(target_path)
    backup_path = _unique_backup(target_path)
    shutil.copy2(target_path, backup_path)
    if sha256_file(backup_path) != old_hash:
        raise ToolError("备份校验失败，已中止写回；原目标未被改动。")

    temp_path = target_path.with_name(
        f"{target_path.name}.tmp_{os.getpid()}_{int(time.time() * 1000)}"
    )
    new_hash = sha256_bytes(rebuilt)
    try:
        with temp_path.open("wb") as handle:
            handle.write(rebuilt)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temp_path, target_path)
    finally:
        if temp_path.exists():
            try:
                temp_path.unlink()
            except OSError:
                pass
    if sha256_file(target_path) != new_hash:
        raise ToolError(
            "写入后的目标文件哈希与预期不一致。\n"
            f"备份仍保存在：{backup_path}"
        )

    changed_lines = sum(a != b for a, b in zip(ja_lines, zh_lines))
    project.update({
        "last_apply": datetime.now().isoformat(timespec="seconds"),
        "last_target": str(target_path),
        "last_backup": str(backup_path),
        "last_build_sha256": new_hash,
        "last_translation_sha256": sha256_file(translation_path),
        "last_changed_lines": changed_lines,
        "last_formatted": formatted_path.name,
        "last_translation_file": str(translation_path),
    })
    project_path = project["_path"]
    meta = {
        key: value for key, value in project.items() if not key.startswith("_")
    }
    project_path.write_text(
        json.dumps(meta, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )

    return {
        "target": target_path,
        "backup": backup_path,
        "formatted": formatted_path,
        "new_sha256": new_hash,
        "old_sha256": old_hash,
        "line_count": line_count,
        "changed_lines": changed_lines,
        "bytes": len(rebuilt),
        "translation": translation_path,
        "project_dir": project_dir,
        "sec5_version": sec5.version,
    }


def open_in_shell(path: Path):
    path = Path(path)
    if not path.exists():
        raise ToolError(f"路径不存在：{path}")
    if os.name == "nt":
        os.startfile(str(path))  # type: ignore[attr-defined]
    else:
        raise ToolError("当前系统不支持此打开方式。")


class SAS5App:
    def __init__(
        self, root: tk.Tk, startup_sec5: Path | None = None, auto_extract: bool = False
    ):
        self.root = root
        self.settings = load_settings()
        self.last_dir = Path(self.settings.get("last_dir") or Path.home())
        if not self.last_dir.is_dir():
            self.last_dir = Path.home()

        root.title(APP_NAME)
        root.geometry("1000x740")
        root.minsize(840, 650)
        try:
            root.tk.call("tk", "scaling", 1.15)
        except tk.TclError:
            pass
        style = ttk.Style(root)
        try:
            style.theme_use("vista")
        except tk.TclError:
            pass
        for font_name in ("TkDefaultFont", "TkTextFont", "TkMenuFont", "TkHeadingFont"):
            try:
                tkfont.nametofont(font_name).configure(
                    family="Microsoft YaHei UI", size=10
                )
            except tk.TclError:
                pass
        style.configure("Title.TLabel", font=("Microsoft YaHei UI", 19, "bold"))
        style.configure("Hint.TLabel", foreground="#555555")
        style.configure("Primary.TButton", padding=(12, 6))

        self.sec5_var = tk.StringVar()
        self.project_var = tk.StringVar()
        self.translation_var = tk.StringVar()
        self.target_var = tk.StringVar()
        self.project_dir: Path | None = None

        self._build()
        self._restore_last_project()
        self._log("准备就绪。先选择原始 .sec5 生成逐行译稿。")
        if startup_sec5 is not None:
            path = Path(startup_sec5).resolve()
            if path.is_file():
                # A caller such as GameTextLab is handing us a detected file:
                # start a fresh extraction instead of reusing the previous project fields.
                self.project_dir = None
                self.project_var.set("")
                self.translation_var.set("")
                self.sec5_var.set(str(path))
                self.target_var.set(str(path))
                self.last_dir = path.parent
                self._log(f"收到外部文件：{path}")
                if auto_extract:
                    self.root.after(250, self.do_extract)
                else:
                    self._log("已填入 SEC5 路径；点击“生成逐行日文 TXT”即可开始。")
            else:
                self._log(f"外部传入的文件不存在：{path}")

    def _build(self):
        outer = ttk.Frame(self.root, padding=16)
        outer.grid(row=0, column=0, sticky="nsew")
        self.root.rowconfigure(0, weight=1)
        self.root.columnconfigure(0, weight=1)
        outer.columnconfigure(0, weight=1)
        outer.rowconfigure(4, weight=1)

        ttk.Label(outer, text=APP_NAME, style="Title.TLabel").grid(
            row=0, column=0, sticky="w"
        )
        ttk.Label(
            outer,
            text="提取纯日文逐行 TXT  →  翻译 zh.lines.txt  →  按行号校验、自动备份并回写 .sec5",
            style="Hint.TLabel",
        ).grid(row=1, column=0, sticky="w", pady=(2, 12))

        extract = ttk.LabelFrame(outer, text="1. 提取逐行译稿", padding=12)
        extract.grid(row=2, column=0, sticky="ew", pady=(0, 10))
        extract.columnconfigure(1, weight=1)
        ttk.Label(extract, text="SEC5 文件").grid(row=0, column=0, sticky="w", padx=(0, 8))
        ttk.Entry(extract, textvariable=self.sec5_var).grid(
            row=0, column=1, sticky="ew", padx=(0, 8)
        )
        ttk.Button(extract, text="选择 .sec5…", command=self.choose_sec5).grid(
            row=0, column=2, sticky="e"
        )
        ttk.Label(
            extract,
            text="会在源文件旁新建一个自包含项目文件夹；原始文件只读快照，不会在这里被改。",
            style="Hint.TLabel",
        ).grid(row=1, column=0, columnspan=3, sticky="w", pady=(7, 8))
        self.extract_button = ttk.Button(
            extract,
            text="生成逐行日文 TXT / 创建翻译项目",
            command=self.do_extract,
            style="Primary.TButton",
        )
        self.extract_button.grid(row=2, column=0, columnspan=2, sticky="w")
        ttk.Label(
            extract,
            text="支持 SEC5 版本：107000 / 108000 / 109000 / 109002 / 110000",
            style="Hint.TLabel",
        ).grid(row=2, column=2, sticky="e")

        apply = ttk.LabelFrame(outer, text="2. 翻译完成后回写", padding=12)
        apply.grid(row=3, column=0, sticky="ew", pady=(0, 10))
        apply.columnconfigure(1, weight=1)
        ttk.Label(apply, text="提取项目").grid(row=0, column=0, sticky="w", padx=(0, 8))
        ttk.Entry(apply, textvariable=self.project_var).grid(
            row=0, column=1, sticky="ew", padx=(0, 8)
        )
        ttk.Button(apply, text="选择 project.json…", command=self.choose_project).grid(
            row=0, column=2, sticky="e"
        )
        ttk.Label(apply, text="中文译稿").grid(
            row=1, column=0, sticky="w", padx=(0, 8), pady=(7, 0)
        )
        ttk.Entry(apply, textvariable=self.translation_var).grid(
            row=1, column=1, sticky="ew", padx=(0, 8), pady=(7, 0)
        )
        ttk.Button(apply, text="选择译稿 TXT…", command=self.choose_translation).grid(
            row=1, column=2, sticky="e", pady=(7, 0)
        )
        ttk.Label(apply, text="回写目标").grid(
            row=2, column=0, sticky="w", padx=(0, 8), pady=(7, 0)
        )
        ttk.Entry(apply, textvariable=self.target_var).grid(
            row=2, column=1, sticky="ew", padx=(0, 8), pady=(7, 0)
        )
        ttk.Button(apply, text="选择目标 .sec5…", command=self.choose_target).grid(
            row=2, column=2, sticky="e", pady=(7, 0)
        )
        ttk.Label(
            apply,
            text="回写前会自动备份当前目标；写回失败或行数、哈希不符时不会覆盖目标。",
            style="Hint.TLabel",
        ).grid(row=3, column=0, columnspan=3, sticky="w", pady=(8, 8))
        buttons = ttk.Frame(apply)
        buttons.grid(row=4, column=0, columnspan=3, sticky="w")
        self.apply_button = ttk.Button(
            buttons,
            text="校验并直接回写",
            command=self.do_apply,
            style="Primary.TButton",
        )
        self.apply_button.pack(side="left")
        self.open_translation_button = ttk.Button(
            buttons, text="打开 zh.lines.txt", command=self.open_translation
        )
        self.open_translation_button.pack(side="left", padx=(8, 0))
        self.open_dir_button = ttk.Button(
            buttons, text="打开项目文件夹", command=self.open_project_dir
        )
        self.open_dir_button.pack(side="left", padx=(8, 0))

        log_frame = ttk.LabelFrame(outer, text="运行记录", padding=8)
        log_frame.grid(row=4, column=0, sticky="nsew")
        log_frame.rowconfigure(0, weight=1)
        log_frame.columnconfigure(0, weight=1)
        self.log_text = tk.Text(
            log_frame,
            height=10,
            wrap="word",
            state="disabled",
            font=("Microsoft YaHei UI", 9),
            background="#fbfbfb",
            relief="flat",
        )
        self.log_text.grid(row=0, column=0, sticky="nsew")
        scroll = ttk.Scrollbar(log_frame, command=self.log_text.yview)
        scroll.grid(row=0, column=1, sticky="ns")
        self.log_text.configure(yscrollcommand=scroll.set)

    def _restore_last_project(self):
        path = self.settings.get("last_project")
        if path and Path(path).is_file():
            try:
                project = load_project(Path(path))
            except ToolError:
                return
            self._fill_project(project)

    def _fill_project(self, project: dict):
        self.project_dir = project["_dir"]
        self.project_var.set(str(project["_path"]))
        translation = project["_translation"]
        if translation.is_file():
            self.translation_var.set(str(translation))
        target = Path(project.get("last_target") or project.get("target_path", ""))
        if str(target) not in ("", "."):
            self.target_var.set(str(target))

    def _remember(self):
        self.settings["last_dir"] = str(self.last_dir)
        if self.project_var.get().strip():
            self.settings["last_project"] = self.project_var.get().strip()
        save_settings(self.settings)

    def _log(self, message: str):
        stamp = datetime.now().strftime("%H:%M:%S")
        self.log_text.configure(state="normal")
        self.log_text.insert("end", f"[{stamp}] {message}\n")
        self.log_text.see("end")
        self.log_text.configure(state="disabled")

    def _working(self, action):
        self.root.configure(cursor="watch")
        self.root.update_idletasks()
        try:
            return action()
        finally:
            self.root.configure(cursor="")

    def choose_sec5(self):
        path = filedialog.askopenfilename(
            title="选择要提取的 SEC5 文件",
            initialdir=str(self.last_dir),
            filetypes=[("SAS5 SEC5", "*.sec5"), ("所有文件", "*.*")],
        )
        if path:
            self.sec5_var.set(path)
            self.target_var.set(path)
            self.last_dir = Path(path).parent
            self._remember()

    def choose_project(self):
        path = filedialog.askopenfilename(
            title="选择提取项目 project.json",
            initialdir=str(self.last_dir),
            filetypes=[("SAS5 提取项目", "*.json"), ("所有文件", "*.*")],
        )
        if not path:
            return
        try:
            project = self._working(lambda: load_project(Path(path)))
        except ToolError as exc:
            messagebox.showerror(APP_NAME, str(exc), parent=self.root)
            return
        except Exception as exc:
            self._show_unexpected(exc)
            return
        self._fill_project(project)
        self.last_dir = Path(path).parent
        self._remember()
        self._log(f"已选择提取项目：{path}")

    def choose_translation(self):
        initial = self.project_dir if self.project_dir else self.last_dir
        path = filedialog.askopenfilename(
            title="选择中文译稿 TXT",
            initialdir=str(initial),
            filetypes=[("TXT 译稿", "*.txt"), ("所有文件", "*.*")],
        )
        if path:
            self.translation_var.set(path)
            self.last_dir = Path(path).parent
            self._remember()

    def choose_target(self):
        initial = Path(self.target_var.get()).parent if self.target_var.get() else self.last_dir
        path = filedialog.askopenfilename(
            title="选择要回写的 .sec5",
            initialdir=str(initial),
            filetypes=[("SAS5 SEC5", "*.sec5"), ("所有文件", "*.*")],
        )
        if path:
            self.target_var.set(path)
            self.last_dir = Path(path).parent
            self._remember()

    def do_extract(self):
        source = Path(self.sec5_var.get().strip())
        if not str(source) or not source.is_file():
            messagebox.showwarning(APP_NAME, "请先选择一个存在的 .sec5 文件。", parent=self.root)
            return
        self._log(f"开始提取：{source}")
        try:
            result = self._working(lambda: create_project(source))
        except core.SAS5Error as exc:
            self._log(f"提取失败：{exc}")
            messagebox.showerror(APP_NAME, f"这个文件无法解析：\n{exc}", parent=self.root)
            return
        except Exception as exc:
            self._show_unexpected(exc)
            return

        self.project_dir = result["project_dir"]
        self.project_var.set(str(result["project_path"]))
        self.translation_var.set(str(result["translation_path"]))
        self.target_var.set(str(source.resolve()))
        self.last_dir = result["project_dir"]
        self._remember()
        fixed = "、".join(map(str, result["fixed_blank_lines"])) or "无"
        self._log(
            f"提取完成：{result['line_count']} 行；SEC5 版本 {result['sec5_version']}；"
            f"固定空白占位行：{fixed}"
        )
        self._log(f"项目文件夹：{result['project_dir']}")
        self._log("下一步：打开 zh.lines.txt 逐行翻译，保持行数不变。")
        messagebox.showinfo(
            APP_NAME,
            "逐行译稿已生成。\n\n"
            f"翻译文件：\n{result['translation_path']}\n\n"
            f"共 {result['line_count']} 行；固定空白占位行：{fixed}。\n\n"
            "请只修改 zh.lines.txt 的正文，保持行数和顺序。\n"
            "翻译完成后回到本工具，点击“校验并直接回写”。",
            parent=self.root,
        )

    def do_apply(self):
        project_text = self.project_var.get().strip()
        translation_text = self.translation_var.get().strip()
        target_text = self.target_var.get().strip()
        if not project_text or not Path(project_text).is_file():
            messagebox.showwarning(APP_NAME, "请先选择提取项目 project.json。", parent=self.root)
            return
        if not translation_text or not Path(translation_text).is_file():
            messagebox.showwarning(APP_NAME, "请先选择中文译稿 TXT。", parent=self.root)
            return
        if not target_text or not Path(target_text).is_file():
            messagebox.showwarning(APP_NAME, "请先选择要回写的目标 .sec5。", parent=self.root)
            return
        if not messagebox.askyesno(
            APP_NAME,
            "即将校验译稿、重建 .sec5，并在自动备份后覆盖：\n\n"
            f"{Path(target_text).resolve()}\n\n是否继续？",
            parent=self.root,
        ):
            return
        self._log("开始校验译稿并重建…")
        try:
            result = self._working(
                lambda: apply_project(
                    Path(project_text), Path(translation_text), Path(target_text)
                )
            )
        except (ToolError, core.SAS5Error) as exc:
            self._log(f"回写中止：{exc}")
            messagebox.showerror(APP_NAME, f"未写回目标文件：\n\n{exc}", parent=self.root)
            return
        except Exception as exc:
            self._show_unexpected(exc)
            return

        self.last_dir = result["project_dir"]
        self._remember()
        self._log(
            f"回写成功：{result['line_count']} 行，修改 {result['changed_lines']} 行；"
            f"新文件 {result['bytes']} 字节。"
        )
        self._log(f"目标：{result['target']}")
        self._log(f"旧文件备份：{result['backup']}")
        self._log(f"带格式中文母本：{result['formatted']}")
        self._log(f"新 SHA-256：{result['new_sha256']}")
        messagebox.showinfo(
            APP_NAME,
            "回写成功。\n\n"
            f"目标文件：\n{result['target']}\n\n"
            f"修改行数：{result['changed_lines']} / {result['line_count']}\n"
            f"旧文件备份：\n{result['backup']}\n\n"
            f"带格式母本：\n{result['formatted']}\n\n"
            f"新文件 SHA-256：\n{result['new_sha256']}",
            parent=self.root,
        )

    def open_translation(self):
        path = Path(self.translation_var.get().strip())
        try:
            open_in_shell(path)
        except (ToolError, OSError) as exc:
            messagebox.showerror(APP_NAME, str(exc), parent=self.root)

    def open_project_dir(self):
        if self.project_dir is None:
            try:
                project = load_project(Path(self.project_var.get().strip()))
                self.project_dir = project["_dir"]
            except (ToolError, OSError):
                messagebox.showwarning(APP_NAME, "请先选择提取项目。", parent=self.root)
                return
        try:
            open_in_shell(self.project_dir)
        except (ToolError, OSError) as exc:
            messagebox.showerror(APP_NAME, str(exc), parent=self.root)

    def _show_unexpected(self, exc: Exception):
        text = "".join(traceback.format_exception_only(type(exc), exc)).strip()
        self._log(f"意外错误：{text}")
        messagebox.showerror(
            APP_NAME, f"发生未预期错误：\n{text}", parent=self.root
        )


def main():
    if os.name == "nt":
        try:
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            try:
                ctypes.windll.user32.SetProcessDPIAware()
            except Exception:
                pass
    args = sys.argv[1:]
    auto_extract = "--auto-extract" in args
    paths = [arg for arg in args if arg != "--auto-extract"]
    startup_sec5 = Path(paths[0]) if paths else None
    root = tk.Tk()
    if os.environ.get("SAS5_GUI_SMOKE_TEST") == "1":
        # Developer smoke test used by the portable launcher test: initialize
        # the real UI without showing it, optionally leave a marker file.
        root.withdraw()
        app = SAS5App(root, startup_sec5=startup_sec5, auto_extract=False)
        if auto_extract and startup_sec5 is not None and startup_sec5.is_file():
            messagebox.showinfo = lambda *a, **k: None
            messagebox.showwarning = lambda *a, **k: None
            messagebox.showerror = lambda *a, **k: None
            app.do_extract()
        root.update_idletasks()
        marker = os.environ.get("SAS5_GUI_SMOKE_MARKER")
        if marker:
            Path(marker).write_text(
                json.dumps(
                    {
                        "sec5": str(startup_sec5) if startup_sec5 else None,
                        "auto_extract": auto_extract,
                        "project": app.project_var.get(),
                    },
                    ensure_ascii=False,
                ),
                encoding="utf-8",
            )
        root.destroy()
        return
    app = SAS5App(root, startup_sec5=startup_sec5, auto_extract=auto_extract)
    root.mainloop()


if __name__ == "__main__":
    main()
