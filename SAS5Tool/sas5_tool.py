"""Inspect, extract, and losslessly rewrite SAS5 (SEC5 110000) scenario files.

The container format and instruction layout follow the SAS5 documentation and
the independently written tool in DazedTL (MIT).  This implementation is kept
dependency-free so it can run with the bundled Python on Windows.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import struct
import sys
from bisect import bisect_left
from itertools import accumulate
from pathlib import Path

VERSIONS = (107000, 108000, 109000, 109002, 110000)
LEGACY = 109000
DIRECT = {0x08, 0x0B, 0x0E, 0x70}
RELATIVE = {0x09, 0x0C, 0x0F, 0x12}
SIZES = {
    **dict.fromkeys(DIRECT | RELATIVE, 4),
    **dict.fromkeys((0x13, 0x17, 0x29, 0x2A, 0x53, 0x55, 0x58, 0x59), 1),
    **dict.fromkeys((0x60, 0x61, 0x79, 0x7B), 1),
    **dict.fromkeys((0x14, 0x18), 2),
    **dict.fromkeys((0x15, 0x19, 0x1B, 0x20, 0x5A, 0x78), 4),
    **dict.fromkeys((0x16, 0x1A, 0x1C), 8),
    0xFE: 5,
}
PLAIN = {
    0x0A, 0x0D, 0x10, 0x11, 0x21, 0x23, 0x24, 0x25, 0x26, 0x28, 0x50, 0x51,
    0x52, 0x54, 0x56, 0x57, 0x5B, 0x5C, 0x5D, 0x5E, 0x62, 0x63, 0x64, 0x65,
    *range(0x30, 0x45), *range(0x71, 0x76), *range(0x80, 0xC6),
    *range(0xC8, 0xE6), 0xFF,
}
RETURN = 0x11
BREAK = b"\x1b\xf8\x01\xff"
TALK_TYPE = "sal/sub_talk.sal::talk::"
SELECT_TYPE = "sal/sub_select.sal::sel_add::"
SKIP_MESSAGE_SCRIPTS = {"sal/sub_standtest.sal", "sal/sub_talk.sal"}
FONT_NAMES = {"ＭＳ ゴシック", "ＭＳ 明朝", "ＭＳ Ｐゴシック"}
FIXED_BLANK_PLACEHOLDER = "【空白占位】"


class SAS5Error(ValueError):
    pass


def u32(data: bytes, at: int) -> int:
    if at < 0 or at + 4 > len(data):
        raise SAS5Error(f"Unexpected end of data at {at:#x}.")
    return struct.unpack_from("<I", data, at)[0]


def cipher(data: bytes, encode: bool = False) -> bytes:
    key, out = 0, bytearray(len(data))
    for at, byte in enumerate(data):
        out[at] = byte ^ key
        key = (key + (out[at] if encode else byte) + 0x12) & 0xFF
    return bytes(out)


def codec(codepage: int) -> str:
    return {932: "cp932", 65001: "utf-8"}.get(codepage, f"cp{codepage}")


class Reader:
    def __init__(self, data: bytes):
        self.data, self.at = data, 0

    def take(self, size: int) -> bytes:
        if size < 0 or self.at + size > len(self.data):
            raise SAS5Error(f"Unexpected end of data at {self.at:#x}.")
        self.at += size
        return self.data[self.at - size:self.at]

    def byte(self) -> int:
        return self.take(1)[0]

    def int(self) -> int:
        return u32(self.take(4), 0)

    def cstring(self) -> bytes:
        end = self.data.find(b"\0", self.at)
        if end < 0:
            raise SAS5Error(f"Unterminated name at {self.at:#x}.")
        return self.take(end + 1 - self.at)[:-1]


def read_option(reader: Reader):
    kind = reader.byte()
    if kind == 0:
        value = []
        for _ in range(reader.int()):
            key = reader.take(reader.int())
            value.append((key, read_option(reader)))
    elif kind == 1:
        value = [read_option(reader) for _ in range(reader.int())]
    elif kind in (2, 4, 5):
        value = reader.int()
    elif kind in (3, 6):
        value = reader.take(reader.int())
    else:
        raise SAS5Error(f"Unknown OPTN type {kind} at {reader.at - 1:#x}.")
    return kind, value


def write_option(option) -> bytes:
    kind, value = option
    out = bytes([kind])
    if kind == 0:
        out += struct.pack("<I", len(value))
        for key, child in value:
            out += struct.pack("<I", len(key)) + key + write_option(child)
    elif kind == 1:
        out += struct.pack("<I", len(value)) + b"".join(map(write_option, value))
    elif kind in (2, 4, 5):
        out += struct.pack("<I", value)
    else:
        out += struct.pack("<I", len(value)) + value
    return out


def map_option(option, change, path=""):
    kind, value = option
    if kind == 0:
        return kind, [
            (key, map_option(child, change, f"{path}/{key.decode('cp932')}"))
            for key, child in value
        ]
    if kind == 1:
        return kind, [
            map_option(child, change, f"{path}/{n}") for n, child in enumerate(value)
        ]
    return kind, change(path, kind, value)


def read_types(data: bytes):
    reader, types = Reader(data), []

    def size():
        kind = reader.byte()
        if kind == 0xFF:
            return types[reader.int()][1]
        if kind == 0:
            primitive = reader.byte()
            if primitive > 8:
                raise SAS5Error(f"Unknown primitive type {primitive}.")
            return (1, 2, 4, 8, 4, 8, 0, 0, 4)[primitive]
        if kind == 1:
            count = reader.int()
            return count * size()
        if kind == 3:
            total = 0
            for _ in range(reader.int()):
                reader.cstring()
                total += size()
            return total
        raise SAS5Error(f"Unknown DTDE type {kind} at {reader.at - 1:#x}.")

    for _ in range(reader.int()):
        name = reader.cstring().decode("cp932", "replace")
        types.append((name, size()))
    if reader.at != len(data):
        raise SAS5Error("DTDE holds more than its types.")
    return types


class Code:
    """Every instruction of a decoded CODE section."""

    def __init__(self, data: bytes, types, scripts, legacy=False):
        self.data, self.types = data, types
        self.width = 4 if legacy else 2
        self.direct = DIRECT | ({0x19} if legacy else set())
        self.starts, self.addresses, self.strings = set(), [], []
        self.expressions, self.texts, self.order = [], [], []
        at = 0
        for limit in sorted({at for _, at in scripts} | {len(data)}):
            while at < limit:
                at = self.item(at, limit)
        self.starts.add(len(data))

    def item(self, at, limit):
        lead = self.data[at]
        self.starts.add(at)
        if lead in (0x1A, 0xFF):
            return at + 1
        if lead == 0x1B:
            return self.command(at, limit)
        if lead == 0x20 or 0x81 <= lead <= 0xFD:
            return self.text(at, limit)
        lists = (self.addresses, self.strings, self.order)
        counts, starts = [len(rows) for rows in lists], set()
        try:
            return self.library(at, limit, starts)
        except SAS5Error:
            for rows, count in zip(lists, counts, strict=True):
                del rows[count:]
            if lead < 0x20:
                raise
            starts.clear()
            return self.text(at, limit)
        finally:
            self.starts |= starts

    def text(self, at, limit):
        end = at
        while end < limit and self.data[end] not in (0x00, 0x1A, 0x1B):
            end += 1
        if end == limit or self.data[end] == 0:
            raise SAS5Error(f"Unreadable CODE at {at:#x}.")
        self.order.append(("text", len(self.texts)))
        self.texts.append((at, end))
        return end

    def command(self, at, limit):
        data, at = self.data, at + 3
        while at < limit and data[at] != 0xFF:
            start = at + 1 + self.width
            end = start + int.from_bytes(data[at + 1:start], "little")
            if end > limit:
                raise SAS5Error(f"The expression at {at:#x} crosses its script's end.")
            self.expressions.append((at + 1, start, end))
            name, at = "", start
            while at < end:
                at, name = self.operation(at, end, name, self.starts)
        if at >= limit:
            raise SAS5Error(f"An unfinished command before {limit:#x}.")
        return at + 1

    def library(self, at, limit, starts):
        name, lead = "", None
        while lead != RETURN:
            lead = self.data[at] if at < limit else None
            at, name = self.operation(at, limit, name, starts)
        return at

    def operation(self, at, limit, name, starts):
        if at >= limit:
            raise SAS5Error(f"Unexpected end of code at {at:#x}.")
        data, op, here = self.data, self.data[at], at
        starts.add(here)
        at += 1
        if op in SIZES:
            size = SIZES[op]
            if op in DIRECT or op in RELATIVE:
                self.addresses.append((at, op in RELATIVE))
            elif op in (0x78, 0x20) and at + 4 <= limit:
                index = u32(data, at)
                name = self.types[index][0] if index < len(self.types) else ""
        elif op == 0x7A:
            if at + 2 > limit or data[at]:
                raise SAS5Error(f"An unknown string kind at {at:#x}.")
            size = 2 + data[at + 1]
            self.string(at + 1, 1, at + 2, at + size, name)
        elif op in (0x1D, 0x1E):
            index = u32(data, at)
            if index >= len(self.types):
                raise SAS5Error(f"An unknown type at {at:#x}.")
            each = self.types[index][1]
            size = 4 + each if op == 0x1D else 8 + each * u32(data, at + 4)
            if op == 0x1E and each == 1:
                self.string(at + 4, 4, at + 8, at + size, name)
        elif op in PLAIN:
            size = 0
        else:
            raise SAS5Error(f"An unknown operation {op:#04x} at {here:#x}.")
        if at + size > limit:
            raise SAS5Error(f"The operand at {at:#x} crosses its end.")
        return at + size, name

    def string(self, field, size, start, end, name):
        self.order.append(("string", len(self.strings)))
        self.strings.append((field, size, start, end, name))

    def target(self, operand, relative):
        value = u32(self.data, operand)
        return (operand + 4 + value) & 0xFFFFFFFF if relative else value


class Sec5:
    def __init__(self, raw: bytes):
        if raw[:4] != b"SEC5":
            raise SAS5Error("This is not a SEC5 file.")
        self.raw, self.version = raw, u32(raw, 4)
        if self.version not in VERSIONS:
            raise SAS5Error(
                f"sec5 version {self.version} is not supported; "
                f"supported versions are {', '.join(map(str, VERSIONS))}."
            )
        reader, self.sections = Reader(raw), []
        reader.at = 8
        while reader.at < len(raw):
            tag = reader.take(4)
            self.sections.append((tag, reader.take(reader.int())))
        self.section = dict(self.sections)
        for tag in (b"CODE", b"CZIT", b"OPTN", b"DTDE", b"CHAR"):
            if tag not in self.section:
                raise SAS5Error(f"The file has no {tag.decode()} section.")
        reader = Reader(self.section[b"CZIT"])
        self.scripts = []
        for _ in range(reader.int()):
            self.scripts.append((reader.cstring(), reader.int()))
        self.czit_tail = reader.data[reader.at:]
        reader = Reader(self.section[b"OPTN"])
        self.options = read_option(reader)
        if reader.at != len(reader.data):
            raise SAS5Error("OPTN holds more than its tree.")
        self.codepage = u32(self.section[b"CHAR"], 0) or 932
        self.code = Code(
            cipher(self.section[b"CODE"]),
            read_types(self.section[b"DTDE"]),
            self.scripts,
            self.version < LEGACY,
        )
        self.script_names = [name.decode("cp932", "replace") for name, _ in self.scripts]

    def exports(self):
        found = []

        def note(path, kind, value):
            if kind == 5 or (kind == 2 and path.startswith("/EXPORT_FUNS/")):
                found.append((path, value))
            return value

        map_option(self.options, note)
        return found

    def problems(self):
        code = self.code
        rows = [
            (f"CODE {operand:#x}", code.target(operand, relative))
            for operand, relative in code.addresses
        ]
        rows += [(f"OPTN{path}", value) for path, value in self.exports()]
        return [
            f"{name} -> {value:#x}" for name, value in rows if value not in code.starts
        ]

    def script(self, at):
        name = ""
        for script, start in self.scripts:
            if start <= at:
                name = script
        return name.decode("cp932", "replace")

    def messages(self):
        found, last = {}, None
        for start, end in self.code.texts:
            if last is not None and self.code.data[found[last][0]:start] == BREAK:
                found[last] = end, [*found[last][1], (start, end)]
            else:
                last = start
                found[start] = end, [(start, end)]
        return found

    def units(self):
        code, encoding = self.code, codec(self.codepage)

        def read(start, end):
            return code.data[start:end].decode(encoding, "replace")

        messages, found, context = self.messages(), [], []
        for kind, index in code.order:
            if kind == "text":
                start = code.texts[index][0]
                if start in messages:
                    found.append({
                        "id": f"CODE/{start:06x}",
                        "kind": "message",
                        "script": self.script(start),
                        "text": "\n".join(read(*line) for line in messages[start][1]),
                        "context": context,
                    })
                    context = []
                continue
            _, _, start, end, name = code.strings[index]
            text = read(start, end)
            if text:
                context.append({"type": name, "text": text})
            if not text.isascii():
                found.append({
                    "id": f"CODE/{start:06x}",
                    "kind": "string",
                    "script": self.script(start),
                    "type": name,
                    "text": text,
                })

        def note(path, kind, value):
            if kind == 3 and not value.isascii():
                text = value.decode(encoding, "replace")
                found.append({"id": f"OPTN{path}", "kind": "option", "text": text})
            return value

        map_option(self.options, note)
        return found

    def rebuild(self, translations, codepage=None):
        problems = self.problems()
        if problems:
            raise SAS5Error("Unmapped addresses: " + "; ".join(problems[:5]))
        source_encoding = codec(self.codepage)
        target_codepage = codepage if codepage is not None else self.codepage
        target_encoding, code = codec(target_codepage), self.code
        # A code-page change affects *every* string, including labels, font
        # names, and punctuation outside the translation scope.  Recode all of
        # them while replacing the reviewed units, otherwise untouched text
        # would be decoded through the new code page and become mojibake.
        convert = target_codepage != self.codepage

        def encode(unit, text):
            try:
                data = text.encode(target_encoding)
            except UnicodeEncodeError as exc:
                raise SAS5Error(f"{unit}: {exc}") from exc
            if any(byte < 0x20 for byte in data):
                raise SAS5Error(f"{unit} holds a control character.")
            return data

        def source(unit, start, end):
            try:
                return code.data[start:end].decode(source_encoding)
            except UnicodeDecodeError as exc:
                raise SAS5Error(
                    f"{unit} at {start:#x} is not valid {source_encoding} text: {exc}"
                ) from exc

        messages = self.messages()
        strings = {row[2]: row for row in code.strings}
        paths = set()
        map_option(self.options, lambda path, kind, _: paths.add((path, kind)))
        options, edits = {}, []
        message_text, string_text = {}, {}
        for unit, text in translations.items():
            place, _, rest = unit.partition("/")
            if place == "OPTN" and ("/" + rest, 3) in paths:
                options["/" + rest] = encode(unit, text)
                continue
            try:
                start = int(rest, 16) if place == "CODE" else None
            except ValueError:
                start = None
            if start in messages:
                lines = text.replace("\r\n", "\n").split("\n")
                if not all(lines):
                    raise SAS5Error(f"{unit} has an empty line.")
                data = BREAK.join(encode(unit, line) for line in lines)
                message_text[start] = data
            elif start in strings:
                string_text[start] = encode(unit, text)
            else:
                raise SAS5Error(
                    f"No unit {unit} in this file. Build from the original .sec5 "
                    "your units came from, never from an already patched file."
                )

        if convert:
            for start, (end, lines) in messages.items():
                if start not in message_text:
                    unit_id = f"CODE/{start:06x}"
                    message_text[start] = BREAK.join(
                        encode(unit_id, source(unit_id, line_start, line_end))
                        for line_start, line_end in lines
                    )
            for start, row in strings.items():
                if start not in string_text:
                    unit_id = f"CODE/{start:06x}"
                    string_text[start] = encode(
                        unit_id, source(unit_id, row[2], row[3])
                    )

        for start, data in message_text.items():
            edits.append((start, messages[start][0], data))
        for start, data in string_text.items():
            field, size, _, end, _ = strings[start]
            if size == 1 and len(data) > 255:
                raise SAS5Error(f"CODE/{start:06x} takes {len(data)} bytes; 255 fit.")
            count = len(data).to_bytes(size, "little")
            edits += [(field, field + size, count), (start, end, data)]
        edits.sort()
        starts = [start for start, _, _ in edits]
        shifts = [0, *accumulate(len(data) - (end - start) for start, end, data in edits)]
        out, at = bytearray(), 0
        for start, end, data in edits:
            out += code.data[at:start] + data
            at = end
        out += code.data[at:]

        def new(old):
            count = bisect_left(starts, old)
            if count and old < edits[count - 1][1]:
                raise SAS5Error(f"An address names the inside of edited text: {old:#x}.")
            return old + shifts[count]

        for operand, relative in code.addresses:
            value, spot = new(code.target(operand, relative)), new(operand)
            if relative:
                value = (value - spot - 4) & 0xFFFFFFFF
            struct.pack_into("<I", out, spot, value)
        for field, start, end in code.expressions:
            length = new(end) - new(start)
            max_length = 0xFFFFFFFF if code.width == 4 else 0xFFFF
            if length > max_length:
                raise SAS5Error(f"The expression at {start:#x} is too long.")
            spot = new(field)
            out[spot:spot + code.width] = length.to_bytes(code.width, "little")
        czit = struct.pack("<I", len(self.scripts))
        for name, start in self.scripts:
            czit += name + b"\0" + struct.pack("<I", new(start))
        exports = {path for path, _ in self.exports()}

        def change(path, kind, value):
            if path in exports:
                return new(value)
            if kind == 3:
                if path in options:
                    return options[path]
                if convert:
                    try:
                        text = value.decode(source_encoding)
                    except UnicodeDecodeError as exc:
                        raise SAS5Error(
                            f"OPTN{path} is not valid {source_encoding} text: {exc}"
                        ) from exc
                    return encode(f"OPTN{path}", text)
            return options.get(path, value)

        changed = {
            b"CODE": cipher(bytes(out), encode=True),
            b"CZIT": czit + self.czit_tail,
            b"OPTN": write_option(map_option(self.options, change)),
        }
        if codepage:
            pages = struct.pack("<3I", codepage, codepage, codepage)
            changed[b"CHAR"] = pages + self.section[b"CHAR"][12:]
        result = self.raw[:8]
        for tag, data in self.sections:
            data = changed.get(tag, data)
            result += tag + struct.pack("<I", len(data)) + data
        return result

    def check(self):
        code, problems = self.code, self.problems()
        print(
            f"{len(code.texts)} texts, {len(code.strings)} strings, "
            f"{len(code.addresses)} addresses, {len(self.exports())} exports"
        )
        for problem in problems:
            print("UNMAPPED", problem)
        if problems:
            return 1
        same = self.rebuild({}) == self.raw
        print("identity rebuild:", "same" if same else "DIFFERENT")
        return 0 if same else 1


def dump_info(sec5: Sec5):
    pages = struct.unpack_from("<4I", sec5.section[b"CHAR"], 0)
    print("version", sec5.version, "code pages", *pages)
    for tag, data in sec5.sections:
        print(f"{tag.decode('ascii', 'replace')} {len(data)} bytes")
    for name, start in sec5.scripts:
        print(f"{start:#08x} {name.decode('cp932', 'replace')}")


def _is_name_unit(unit):
    return unit["kind"] == "string" and (
        unit.get("type") == TALK_TYPE
        or (
            unit.get("script") == "sal/sub_talk.sal"
            and unit.get("type") == ""
        )
    )


def translation_units(sec5: Sec5):
    """The reviewed player-facing scope, in script order, without nameplates."""
    selected = []
    for unit in sec5.units():
        if _is_name_unit(unit):
            continue
        if unit["kind"] == "message":
            if unit.get("script") not in SKIP_MESSAGE_SCRIPTS:
                selected.append(unit)
        elif unit["kind"] == "option":
            if not unit["id"].startswith("OPTN/VirtualFontMappings/"):
                selected.append(unit)
        elif unit["kind"] == "string":
            if unit.get("type") == SELECT_TYPE:
                selected.append(unit)
            elif (
                unit.get("type") == ""
                and unit.get("script") not in SKIP_MESSAGE_SCRIPTS
                and unit["text"] not in FONT_NAMES
            ):
                selected.append(unit)

    script_order = {
        name.decode("cp932", "replace"): index
        for index, (name, _) in enumerate(sec5.scripts)
    }
    original_order = {unit["id"]: index for index, unit in enumerate(sec5.units())}
    selected.sort(
        key=lambda unit: (
            0 if unit["kind"] == "option" else 1,
            script_order.get(unit.get("script"), -1),
            original_order[unit["id"]],
        )
    )
    return selected


def canonical_names(sec5: Sec5):
    """Original spelling and all unit IDs of each shared nameplate string."""
    units = sec5.units()
    order, grouped = [], {}
    for unit in units:
        if not _is_name_unit(unit):
            continue
        text = unit["text"]
        if text not in grouped:
            order.append(text)
            grouped[text] = []
        grouped[text].append(unit["id"])
    return [(name, grouped[name]) for name in order]


def _unit_role(unit, speaker=None):
    if unit["kind"] == "message":
        if unit.get("script") == "sal/01_init.sal":
            return "系统提示"
        if unit.get("script") == "sal/02_menu.sal":
            return "菜单/制作名单"
        return "对话" if speaker else "旁白"
    if unit["kind"] == "option":
        return "设置/标题"
    if unit.get("type") == SELECT_TYPE:
        return "选项"
    return "标题/界面"


def _speaker(unit):
    names = [
        item["text"]
        for item in unit.get("context", [])
        if item.get("type") == TALK_TYPE
    ]
    return "、".join(names) if names else None


def render_translation_txt(
    sec5: Sec5, source_name: str, overrides=None, title=None
) -> str:
    """The formatted master, optionally with translated bodies substituted."""
    units = translation_units(sec5)
    names = canonical_names(sec5)
    overrides = overrides or {}
    raw_hash = hashlib.sha256(sec5.raw).hexdigest()
    lines = [
        title or "# solfa38.sec5 日文文本（翻译用）",
        f"# 原文件：{source_name}",
        f"# 原文件 SHA-256：{raw_hash}",
        f"# 文件版本：SEC5 {sec5.version}；原代码页：{sec5.codepage}",
        f"# 单元数：{len(names)} 个人名 + {len(units)} 个文本单元",
        "#",
        "# 翻译规则：",
        "# 1. 只修改每个 @@BEGIN 与 @@END 之间的文本；不要修改、翻译或删除任何以 @@ 开头的行。",
        "# 2. 对话中的换行表示游戏内换行。可以改换行位置，但不要插入空行。",
        "# 3. 标题、选项、设置项通常要写成一行；人物名会同步应用到所有对话人名处。",
        "# 4. 请保持 UTF-8 编码。翻译稿中的单元顺序可以不变，也可以调整；回填以 unit 编号为准。",
        "# 5. 本文件只覆盖 sec5 内的可见剧情与界面文本，不含 exe、图片和音频。",
        "#",
        "# 分区：人物名 / 设置标题 / 按原始顺序排列的脚本正文。",
        "",
        "# ============================================================",
        "# 人物名（同一人物的所有对话人名共用此译名）",
        "# ============================================================",
    ]
    for name, ids in names:
        body = overrides.get(f"NAME/{name}", name)
        lines += [
            "",
            "@@BEGIN",
            f"@@unit=NAME/{name}",
            "@@role=人物名",
            "@@scope=sal/sub_talk.sal::talk::（全部同名出现处）",
            body,
            "@@END",
        ]

    unit_groups = []
    for unit in units:
        group = "OPTN" if unit["kind"] == "option" else unit["script"]
        if not unit_groups or unit_groups[-1][0] != group:
            unit_groups.append((group, []))
        unit_groups[-1][1].append(unit)

    for group, group_units in unit_groups:
        lines += [
            "",
            "# ============================================================",
            f"# {group}",
            "# ============================================================",
        ]
        for unit in group_units:
            speaker = _speaker(unit) if unit["kind"] == "message" else None
            lines += ["", "@@BEGIN", f"@@unit={unit['id']}"]
            if group != "OPTN":
                lines.append(f"@@script={group}")
            else:
                lines.append("@@section=OPTN")
            lines.append(f"@@role={_unit_role(unit, speaker)}")
            if speaker:
                lines.append(f"@@speaker={speaker}")
            lines.append(overrides.get(unit["id"], unit["text"]))
            lines.append("@@END")
    return "\n".join(lines) + "\n"


def line_records(sec5: Sec5):
    """One record per game-display line, with a stable unit and part index."""
    records = []
    for name, _ in canonical_names(sec5):
        records.append({
            "display": name,
            "source_text": name,
            "unit": f"NAME/{name}",
            "kind": "name",
            "role": "人物名",
            "speaker": "",
            "part": 1,
            "parts": 1,
            "fixed_blank": False,
            "is_name": True,
        })
    for unit in translation_units(sec5):
        speaker = _speaker(unit) if unit["kind"] == "message" else None
        role = _unit_role(unit, speaker)
        if unit["kind"] == "message":
            parts = unit["text"].split("\n")
        else:
            if "\n" in unit["text"]:
                raise SAS5Error(f"非消息单元 {unit['id']} 意外含有多行。")
            parts = [unit["text"]]
        for number, part in enumerate(parts, 1):
            fixed_blank = not part.strip()
            records.append({
                "display": FIXED_BLANK_PLACEHOLDER if fixed_blank else part,
                "source_text": part,
                "unit": unit["id"],
                "kind": unit["kind"],
                "role": role,
                "speaker": speaker or "",
                "part": number,
                "parts": len(parts),
                "fixed_blank": fixed_blank,
                "is_name": False,
            })
    return records


def render_lines_txt(sec5: Sec5) -> str:
    """A pure line-oriented source: exactly one display line per text line."""
    return "\n".join(record["display"] for record in line_records(sec5)) + "\n"


def render_line_index(sec5: Sec5) -> str:
    rows = ["line\tunit\tkind\trole\tspeaker\tpart\tparts\tfixed_blank"]
    for number, record in enumerate(line_records(sec5), 1):
        rows.append(
            "\t".join(
                str(value)
                for value in (
                    number,
                    record["unit"],
                    record["kind"],
                    record["role"],
                    record["speaker"],
                    record["part"],
                    record["parts"],
                    "yes" if record["fixed_blank"] else "no",
                )
            )
        )
    return "\n".join(rows) + "\n"


def read_logical_lines(path: Path):
    """Read a TXT as exact LF-delimited lines, removing only one final terminator."""
    text = path.read_text(encoding="utf-8-sig")
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    if text.endswith("\n"):
        text = text[:-1]
    return [] if not text else text.split("\n")


def _leading_whitespace(text: str) -> str:
    length = 0
    while length < len(text) and text[length].isspace():
        length += 1
    return text[:length]


def blocks_from_line_translations(sec5: Sec5, ja_lines, zh_lines):
    """Reassemble line-by-line translations into the formatted master's blocks."""
    records = line_records(sec5)
    if len(ja_lines) != len(records):
        raise SAS5Error(
            f"日文逐行参考应为 {len(records)} 行；实际为 {len(ja_lines)} 行。"
        )
    for number, (got, record) in enumerate(zip(ja_lines, records), 1):
        if got != record["display"]:
            if record["fixed_blank"] and got.strip() in ("", FIXED_BLANK_PLACEHOLDER):
                continue
            raise SAS5Error(
                f"日文逐行参考第 {number} 行与原始提取结果不一致；"
                "请确认使用的是原始日文 TXT，而不是已编辑的版本。"
            )

    if len(zh_lines) != len(records):
        if len(zh_lines) < len(records):
            missing = len(records) - len(zh_lines)
            detail = f"缺少 {missing} 行，首个缺少位置约为第 {len(zh_lines) + 1} 行"
        else:
            extra = len(zh_lines) - len(records)
            detail = f"多出 {extra} 行，首个多出位置约为第 {len(records) + 1} 行"
        raise SAS5Error(
            f"中文译稿必须严格为 {len(records)} 行；实际为 {len(zh_lines)} 行（{detail}）。"
        )

    blocks = {}
    pending_messages = {}
    expected_parts = {}
    for number, (record, translated) in enumerate(zip(records, zh_lines), 1):
        if record["is_name"]:
            text = translated.strip()
            if not text:
                raise SAS5Error(f"中文译稿第 {number} 行（人物名）为空。")
            if any(char in text for char in "\t\r\n"):
                raise SAS5Error(f"中文译稿第 {number} 行（人物名）不能含制表符或换行。")
            blocks[record["unit"]] = {"text": text}
            continue

        if record["fixed_blank"]:
            # This source line is a visible spacer (a full-width space) in-game.
            # It stays usable even if an editor trimmed the blank placeholder.
            text = record["source_text"]
        else:
            if not translated.strip():
                raise SAS5Error(f"中文译稿第 {number} 行为空；该行必须提供译文。")
            text = translated
            prefix = _leading_whitespace(record["source_text"])
            if prefix and not text[:1].isspace():
                text = prefix + text

        if record["kind"] == "message":
            unit_id = record["unit"]
            pending_messages.setdefault(unit_id, []).append((record["part"], text))
            expected_parts[unit_id] = record["parts"]
        else:
            if "\t" in text:
                raise SAS5Error(f"中文译稿第 {number} 行含制表符。")
            blocks[record["unit"]] = {"text": text}

    for unit_id, rows in pending_messages.items():
        rows.sort(key=lambda item: item[0])
        parts = [part for part, _ in rows]
        expected = list(range(1, expected_parts[unit_id] + 1))
        if parts != expected:
            raise SAS5Error(
                f"消息 {unit_id} 的逐行译文不完整：需要行 {expected}，得到 {parts}。"
            )
        text = "\n".join(part for _, part in rows)
        if any(not part for part in text.split("\n")):
            raise SAS5Error(f"消息 {unit_id} 合并后出现空行。")
        blocks[unit_id] = {"text": text}

    # This also proves every expected unit/name exists and no unexpected one slipped in.
    translations_from_blocks(sec5, blocks)
    return blocks


def overrides_from_blocks(sec5: Sec5, blocks):
    overrides = {}
    for name, _ in canonical_names(sec5):
        overrides[f"NAME/{name}"] = blocks[f"NAME/{name}"]["text"]
    for unit in translation_units(sec5):
        overrides[unit["id"]] = blocks[unit["id"]]["text"]
    return overrides


def parse_translation_txt(path: Path):
    """Parse translation blocks, tolerating CRLF, BOM, and reordered blocks."""
    text = path.read_text(encoding="utf-8-sig")
    raw_lines = text.splitlines()
    blocks, errors = {}, []
    current = None
    for number, raw in enumerate(raw_lines, 1):
        line = raw.rstrip("\r")
        stripped = line.strip()
        if current is None:
            if not stripped or stripped.startswith("#"):
                continue
            if stripped == "@@BEGIN":
                current = {"start": number, "meta": [], "body": [], "in_body": False}
                continue
            errors.append(f"第 {number} 行：单元标记之外出现意外内容：{stripped[:60]!r}")
            continue
        if not current["in_body"]:
            if stripped.startswith("@@"):
                if stripped == "@@END":
                    errors.append(f"第 {number} 行：@@END 之前缺少正文。")
                    current = None
                elif stripped == "@@BEGIN":
                    errors.append(f"第 {current['start']} 行开始的单元尚未结束。")
                    current = {"start": number, "meta": [], "body": [], "in_body": False}
                else:
                    current["meta"].append(stripped)
                continue
            current["in_body"] = True
            if stripped == "@@END":
                errors.append(f"第 {number} 行：@@END 之前缺少正文。")
                current = None
                continue
            current["body"].append(line)
            continue
        if stripped == "@@END":
            meta = {}
            for item in current["meta"]:
                key, sep, value = item[2:].partition("=")
                if not sep or not key:
                    errors.append(f"第 {current['start']} 行开始的单元含非法元数据：{item!r}")
                    continue
                meta[key] = value
            unit = meta.get("unit")
            if not unit:
                errors.append(f"第 {current['start']} 行开始的单元缺少 @@unit。")
            else:
                body = "\n".join(current["body"]).strip("\n")
                if not body:
                    errors.append(f"单元 {unit} 的正文为空。")
                if unit in blocks:
                    errors.append(f"单元 {unit} 重复出现（第二次在第 {current['start']} 行附近）。")
                else:
                    blocks[unit] = {"text": body, "meta": meta, "line": current["start"]}
            current = None
            continue
        if stripped == "@@BEGIN":
            errors.append(f"第 {current['start']} 行开始的单元尚未结束，第 {number} 行又出现 @@BEGIN。")
            current = {"start": number, "meta": [], "body": [], "in_body": False}
            continue
        if stripped.startswith("@@"):
            errors.append(f"第 {number} 行：正文中出现意外的 @@ 标记：{stripped[:60]!r}")
            continue
        current["body"].append(line)
    if current is not None:
        errors.append(f"第 {current['start']} 行开始的单元没有 @@END。")
    return blocks, errors


def translations_from_blocks(sec5: Sec5, blocks):
    """Validate the translation scope and expand shared nameplates to unit IDs."""
    selected = translation_units(sec5)
    names = canonical_names(sec5)
    expected = {f"NAME/{name}" for name, _ in names}
    expected.update(unit["id"] for unit in selected)
    errors = []
    missing = sorted(expected - set(blocks))
    extra = sorted(set(blocks) - expected)
    if missing:
        errors.append("缺少单元：" + "、".join(missing[:12]) + (" …" if len(missing) > 12 else ""))
    if extra:
        errors.append("多出未知单元：" + "、".join(extra[:12]) + (" …" if len(extra) > 12 else ""))
    if errors:
        raise SAS5Error("\n".join(errors))

    translations = {}
    for name, ids in names:
        text = blocks[f"NAME/{name}"]["text"]
        if "\n" in text:
            raise SAS5Error(f"人物名 {name} 必须写成一行。")
        for unit_id in ids:
            translations[unit_id] = text
    for unit in selected:
        text = blocks[unit["id"]]["text"]
        if unit["kind"] == "message":
            if any(not line for line in text.split("\n")):
                raise SAS5Error(f"消息 {unit['id']} 中不能有空行。")
        elif "\n" in text:
            raise SAS5Error(f"{unit['kind']} {unit['id']} 必须写成一行。")
        translations[unit["id"]] = text
    return translations


def patch_from_txt(sec5: Sec5, blocks, codepage=None) -> bytes:
    translations = translations_from_blocks(sec5, blocks)
    return sec5.rebuild(translations, codepage)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name, *extra in (
        ("info",),
        ("check",),
        ("decode", "out"),
        ("units", "out"),
        ("patch", "translations", "out"),
        ("extract", "out"),
        ("apply", "translations", "out"),
    ):
        command = commands.add_parser(name)
        for argument in ("sec5", *extra):
            command.add_argument(argument, type=Path)
        if name in ("patch", "apply"):
            command.add_argument("--codepage", type=int)
    line_command = commands.add_parser("lines")
    line_command.add_argument("sec5", type=Path)
    line_command.add_argument("out", type=Path)
    line_command.add_argument("--index", type=Path)
    from_lines = commands.add_parser("from-lines")
    from_lines.add_argument("sec5", type=Path)
    from_lines.add_argument("ja_lines", type=Path)
    from_lines.add_argument("zh_lines", type=Path)
    from_lines.add_argument("formatted_out", type=Path)
    from_lines.add_argument("--sec5-out", type=Path)
    from_lines.add_argument("--codepage", type=int, default=65001)
    args = parser.parse_args()
    sec5 = Sec5(args.sec5.read_bytes())
    if args.command == "info":
        dump_info(sec5)
    elif args.command == "check":
        return sec5.check()
    elif args.command == "decode":
        args.out.mkdir(parents=True, exist_ok=True)
        groups = {}
        for unit in sec5.units():
            groups.setdefault(unit.get("script") or "OPTN", []).append(unit["text"])
        for name, texts in groups.items():
            path = args.out / (name.replace("/", "_").replace("\\", "_") + ".txt")
            path.write_text("\n".join(texts) + "\n", encoding="utf-8", newline="\n")
    elif args.command == "units":
        text = json.dumps(sec5.units(), ensure_ascii=False, indent=1)
        args.out.write_text(text + "\n", encoding="utf-8", newline="\n")
    elif args.command == "extract":
        text = render_translation_txt(sec5, args.sec5.name)
        args.out.write_text(text, encoding="utf-8-sig", newline="\r\n")
        print(
            f"已写出 {len(canonical_names(sec5))} 个人名和 "
            f"{len(translation_units(sec5))} 个文本单元：{args.out}"
        )
    elif args.command == "lines":
        text = render_lines_txt(sec5)
        args.out.write_text(text, encoding="utf-8-sig", newline="\r\n")
        records = line_records(sec5)
        if args.index:
            args.index.write_text(
                render_line_index(sec5), encoding="utf-8-sig", newline="\r\n"
            )
        fixed = [
            number for number, record in enumerate(records, 1)
            if record["fixed_blank"]
        ]
        print(
            f"已写出逐行日文 TXT：{args.out}（{len(records)} 行，"
            f"{len(canonical_names(sec5))} 个人名先行，"
            f"固定空白占位行：{fixed}）"
        )
    elif args.command == "from-lines":
        ja_lines = read_logical_lines(args.ja_lines)
        zh_lines = read_logical_lines(args.zh_lines)
        blocks = blocks_from_line_translations(sec5, ja_lines, zh_lines)
        overrides = overrides_from_blocks(sec5, blocks)
        formatted = render_translation_txt(
            sec5,
            args.sec5.name,
            overrides=overrides,
            title="# solfa38.sec5 中文回填母本（由逐行译稿按行号回填生成的带格式 TXT）",
        )
        args.formatted_out.write_text(formatted, encoding="utf-8-sig", newline="\r\n")
        print(f"已合并逐行译文并写出带格式 TXT：{args.formatted_out}")
        if args.sec5_out:
            translations = translations_from_blocks(sec5, blocks)
            data = sec5.rebuild(translations, args.codepage)
            args.sec5_out.write_bytes(data)
            print(f"已重建 SEC5：{args.sec5_out}（{len(data)} 字节）")
    elif args.command == "apply":
        blocks, errors = parse_translation_txt(args.translations)
        if errors:
            raise SAS5Error("\n".join(errors[:12]))
        args.out.write_bytes(patch_from_txt(sec5, blocks, args.codepage))
        print(f"已重建：{args.out}（{args.out.stat().st_size} 字节）")
    else:
        translations = json.loads(args.translations.read_text(encoding="utf-8-sig"))
        args.out.write_bytes(sec5.rebuild(translations, args.codepage))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except SAS5Error as exc:
        sys.exit(str(exc))
