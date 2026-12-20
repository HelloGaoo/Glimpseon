#!/usr/bin/env python3
# Glimpseon
# Copyright (C) 2026 HelloGaoo
#
# This program is free software: you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation, either version 3 of the License, or
# (at your option) any later version.
#
# This program is distributed in the hope that it will be useful,
# but WITHOUT ANY WARRANTY; without even the implied warranty of
# MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
# GNU General Public License for more details.
#
# You should have received a copy of the GNU General Public License
# along with this program.  If not, see <https://www.gnu.org/licenses/>.

"""Glimpseon 冒烟回归.

用法: python tools/smoke-test.py [--exe PATH] [--keep]
环境变量: SMOKE_MAX_STARTUP / SMOKE_MAX_GAP / SMOKE_MIN_COMPONENTS / SMOKE_SETTLE_SECONDS
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_EXE = REPO_ROOT / "app-1.0.0" / "GlimpseonMain.exe"

RE_STARTUP = re.compile(r"总启动耗时([0-9.]+)s")
RE_WIDGETS = re.compile(r"共加载(\d+)个组件")
RE_PLUGINS = re.compile(r"\[插件\] 扫描 (\d+) 加载成功 (\d+) 失败 (\d+)")
RE_GAP = re.compile(r"\[JANK\] frame gap (\d+)ms")
RE_GRID = re.compile(r"批量注册组件 当前总数 (\d+)")


def env_int(name: str, default: int) -> int:
    try:
        return int(os.environ.get(name, "").strip() or default)
    except ValueError:
        return default


def env_float(name: str, default: float) -> float:
    try:
        return float(os.environ.get(name, "").strip() or default)
    except ValueError:
        return default


def kill_stale() -> None:
    subprocess.run(
        ["taskkill", "/F", "/IM", "GlimpseonMain.exe"],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        check=False,
    )


def read_logs(log_dir: Path) -> str:
    if not log_dir.is_dir():
        return ""
    chunks: list[str] = []
    for path in sorted(log_dir.glob("app_*.log")):
        try:
            chunks.append(path.read_text(encoding="utf-8", errors="replace"))
        except OSError:
            continue
    return "\n".join(chunks)


def main() -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

    parser = argparse.ArgumentParser(description="Glimpseon smoke regression")
    parser.add_argument("--exe", default=str(DEFAULT_EXE), help="GlimpseonMain.exe path")
    parser.add_argument("--keep", action="store_true", help="keep isolated data directory")
    args = parser.parse_args()

    exe = Path(args.exe).resolve()
    if not exe.is_file():
        print(f"[FAIL] 未找到主程序: {exe}")
        return 1

    max_startup = env_float("SMOKE_MAX_STARTUP", 12.0)
    max_gap = env_int("SMOKE_MAX_GAP", 200)
    settle = env_float("SMOKE_SETTLE_SECONDS", 5.0)

    app_dir = exe.parent
    root = Path(tempfile.mkdtemp(prefix="glimpseon-smoke-"))
    data_dir = root / "data"
    data_dir.mkdir(parents=True, exist_ok=True)

    # 复用配置
    src_config = REPO_ROOT / "data" / "config"
    if src_config.is_dir():
        shutil.copytree(src_config, data_dir / "config", dirs_exist_ok=True)

    # 布局期望
    expected_widgets: int | None = None
    layout_path = data_dir / "config" / "home_layout.json"
    try:
        layout = json.loads(layout_path.read_text(encoding="utf-8-sig"))
        pages = layout.get("pages") or []
        expected_widgets = sum(len(page.get("components") or []) for page in pages if isinstance(page, dict))
    except Exception:
        expected_widgets = None
    min_widgets = env_int("SMOKE_MIN_COMPONENTS", 0 if expected_widgets is not None else 1)

    env = os.environ.copy()
    env["Glimpseon_PackageRoot"] = str(root)
    env["Glimpseon_AppDir"] = str(app_dir)
    env["GLIMPSEON_JANK"] = "1"

    kill_stale()
    log_dir = data_dir / "log"

    print(f"[smoke] exe={exe}")
    print(f"[smoke] data={root}")
    proc = subprocess.Popen([str(exe)], cwd=str(app_dir), env=env)

    startup_seconds: float | None = None
    deadline = time.time() + 40.0
    try:
        while time.time() < deadline:
            if proc.poll() is not None:
                print(f"[FAIL] 主进程提前退出 code={proc.returncode}")
                break
            text = read_logs(log_dir)
            match = RE_STARTUP.search(text)
            if match:
                startup_seconds = float(match.group(1))
                break
            time.sleep(0.2)

        if startup_seconds is not None:
            time.sleep(max(0.0, settle))
    finally:
        subprocess.run(
            ["taskkill", "/F", "/T", "/PID", str(proc.pid)],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
        )
        try:
            proc.wait(timeout=8)
        except Exception:
            pass

    time.sleep(0.3)
    log_text = read_logs(log_dir)
    if not log_text.strip():
        print("[FAIL] 未生成运行日志")
        if not args.keep:
            shutil.rmtree(root, ignore_errors=True)
        return 1

    lines = log_text.splitlines()
    failures: list[str] = []

    match = RE_STARTUP.search(log_text)
    if not match:
        failures.append("缺少启动耗时日志")
        print("[FAIL] 启动耗时: 未记录")
    else:
        startup_seconds = float(match.group(1))
        ok = startup_seconds <= max_startup
        print(f"[{'PASS' if ok else 'FAIL'}] 启动耗时: {startup_seconds:.2f}s (上限 {max_startup:.1f}s)")
        if not ok:
            failures.append(f"启动耗时 {startup_seconds:.2f}s 超过上限 {max_startup:.1f}s")

    widget_matches = RE_WIDGETS.findall(log_text)
    if not widget_matches:
        failures.append("缺少组件加载日志")
        print("[FAIL] 组件加载数: 未记录")
    else:
        widgets = int(widget_matches[-1])
        grid_matches = RE_GRID.findall(log_text)
        grid = grid_matches[-1] if grid_matches else "?"
        if expected_widgets is not None:
            ok = widgets >= expected_widgets and widgets >= min_widgets
            expect_text = f"布局 {expected_widgets}"
        else:
            ok = widgets >= min_widgets
            expect_text = f"下限 {min_widgets}"
        print(f"[{'PASS' if ok else 'FAIL'}] 组件加载数: {widgets} (期望 {expect_text}, 注册总数 {grid})")
        if not ok:
            failures.append(f"组件加载数 {widgets} 不等于期望 {expect_text}")

    plugin_matches = RE_PLUGINS.findall(log_text)
    if plugin_matches:
        scanned, loaded, failed = (int(x) for x in plugin_matches[-1])
        ok = failed == 0
        print(f"[{'PASS' if ok else 'FAIL'}] 插件扫描: 总数 {scanned} 成功 {loaded} 失败 {failed}")
        if not ok:
            failures.append(f"插件加载失败 {failed} 个")
    else:
        print("[WARN] 插件扫描: 未记录")

    jank_started = "[JANK] ShowStart" in log_text
    gaps = [int(x) for x in RE_GAP.findall(log_text)]
    worst = max(gaps) if gaps else 0
    ok = jank_started and worst <= max_gap
    print(f"[{'PASS' if ok else 'FAIL'}] 帧间隔: 最差 {worst}ms, 超阈值记录 {len(gaps)} 条 (上限 {max_gap}ms)")
    if not jank_started:
        failures.append("未记录 [JANK] ShowStart, GLIMPSEON_JANK=1 未生效")
    if worst > max_gap:
        failures.append(f"帧间隔 {worst}ms 超过上限 {max_gap}ms")

    errors = [line for line in lines if "|ERROR|" in line or "|CRITICAL|" in line]
    ok = len(errors) == 0
    print(f"[{'PASS' if ok else 'FAIL'}] 错误日志: {len(errors)} 条")
    if errors:
        failures.append(f"日志存在 {len(errors)} 条 ERROR")
        for line in errors[:5]:
            print(f"    {line[:200]}")

    if not args.keep:
        shutil.rmtree(root, ignore_errors=True)
    else:
        print(f"[smoke] kept: {root}")

    if failures:
        print("SMOKE FAILED:")
        for item in failures:
            print(f"  - {item}")
        return 1
    print("SMOKE OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
