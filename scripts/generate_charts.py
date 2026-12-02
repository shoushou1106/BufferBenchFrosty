#!/usr/bin/env -S uv run
# /// script
# requires-python = ">=3.11"
# dependencies = [
#   "matplotlib>=3.9",
# ]
# ///
"""
AI-Generated helper script: exports BenchmarkDotNet *-report-full.json outputs into dark-mode PNG charts.

Works identically on macOS and Windows:
    uv run scripts/generate_charts.py
    uv run scripts/generate_charts.py --results BenchmarkDotNet.Artifacts/results --out docs/charts
"""

from __future__ import annotations

import argparse
import json
from dataclasses import dataclass
from pathlib import Path

import matplotlib.pyplot as plt
import matplotlib.patches as mpatches


# Discord dark theme palette
BG_FIGURE = "#1e1f22"
BG_AXES = "#2b2d31"
TEXT_PRIMARY = "#f2f3f5"
TEXT_MUTED = "#b5bac1"
GRID_COLOR = "#3f4147"

COLOR_NATIVE = "#f0b232"       # Warm amber: modernized NativeMemory baseline
COLOR_NAIVE_GC = "#ed4245"     # Red: naive byte[] / per-item alloc
COLOR_UNINIT_GC = "#eb459e"    # Pink/magenta: GC.AllocateUninitializedArray / MemoryStream zero-copy
COLOR_POOLED = "#23a55a"       # Green: ArrayPool / MemoryPool / CommunityToolkit Buffers
COLOR_STACK = "#5865f2"        # Blurple: stackalloc + Span<byte>


@dataclass
class BenchRow:
    type_name: str
    method_name: str
    display_name: str
    parameters: str
    mean_ns: float
    error_ns: float
    allocated_bytes: int | None
    gen2_per_1k: float


SCENARIO_META: dict[str, tuple[int, str, str]] = {
    "SmallTempBufferBenchmarks": (
        1,
        "01_small_temp_buffers.png",
        "Scenario 1: Small Temporary Scratch Buffers (Lower is Faster)",
    ),
    "LargeTransientBufferBenchmarks": (
        2,
        "02_large_transient_buffers.png",
        "Scenario 2: Large Transient Buffers across LOH & OS Thresholds (Lower is Faster)",
    ),
    "OwnedReturnBufferBenchmarks": (
        3,
        "03_owned_return_buffers.png",
        "Scenario 3: Returning an Owned Buffer Across an API Boundary (Lower is Faster)",
    ),
    "GrowingStreamBenchmarks": (
        4,
        "04_growing_stream.png",
        "Scenario 4: Growing Sequential Writer — Unknown Final Size (Lower is Faster)",
    ),
    "BatchSmallBuffersBenchmarks": (
        5,
        "05_batch_small_buffers.png",
        "Scenario 5: Holding 500 Small Variable-Sized Buffers Simultaneously (Lower is Faster)",
    ),
}

SHORT_LABELS: dict[str, str] = {
    "RawNativeMemory": "Raw NativeMemory\n(Alloc + Free)",
    "NativeBlockClass": "NativeBlock<byte>\n(class wrapper)",
    "ManagedNewArray": "new byte[N]\n(Gen0)",
    "ArrayPoolRentReturn": "ArrayPool<byte>\n(BCL Rent/Return)",
    "SpanOwnerAllocate": "SpanOwner<byte>\n(CommunityToolkit)",
    "StackAllocSpan": "stackalloc\n+ Span<byte>",
    "RawNativeMemoryAlloc": "Raw NativeMemory\n.Alloc",
    "RawNativeMemoryAllocZeroed": "Raw NativeMemory\n.AllocZeroed",
    "ManagedNewArrayNaive": "new byte[N]\n(unpooled LOH)",
    "ManagedUninitializedArray": "GC.Allocate\nUninitializedArray",
    "MemoryPoolIMemoryOwner": "MemoryPool.Shared\n(BCL IMemoryOwner)",
    "ReturnNativeBlock": "Return\nNativeBlock<byte>",
    "ReturnByteArrayZeroed": "Return\nnew byte[N]",
    "ReturnByteArrayUninitialized": "Return GC.Allocate\nUninitializedArray",
    "ReturnMemoryOwner": "Return MemoryOwner\n(CommunityToolkit)",
    "NativeBlockStreamExponential": "NativeBlockStream\n(2x Realloc)",
    "MemoryStreamToArray": "MemoryStream\n+ ToArray()",
    "MemoryStreamTryGetBuffer": "MemoryStream\n+ TryGetBuffer",
    "ArrayPoolBufferWriterDirectly": "ArrayPoolBufferWriter\n(CommunityToolkit)",
    "ListOfNativeBlocks": "List<NativeBlock>\n(500x Alloc/Free)",
    "ListOfByteArraysPerItemStream": "List<byte[]>\n(500x MemStream)",
    "ListOfByteArraysReusableStream": "List<byte[]>\n(1x MemStream)",
    "SafePoolRanges": "Pool + Ranges\n(BufferWriter+SpanOwner)",
}


def pick_color(method_name: str) -> str:
    if "StackAlloc" in method_name:
        return COLOR_STACK
    if (
        "Pool" in method_name
        or "Arena" in method_name
        or "SpanOwner" in method_name
        or "MemoryOwner" in method_name
    ):
        return COLOR_POOLED
    if "Native" in method_name:
        return COLOR_NATIVE
    if "Uninitialized" in method_name or "TryGetBuffer" in method_name or "ReusableStream" in method_name:
        return COLOR_UNINIT_GC
    return COLOR_NAIVE_GC


def format_param(param: str) -> str:
    if "=" not in param:
        return param or "Default"
    key, raw = [p.strip() for p in param.split("=", 1)]
    try:
        val = int(raw)
    except ValueError:
        return param
    if "size" in key.lower():
        if val >= 1024 * 1024 and val % (1024 * 1024) == 0:
            return f"{val // (1024 * 1024)} MB"
        if val >= 1024 and val % 1024 == 0:
            return f"{val // 1024} KB"
        return f"{val} B"
    return f"{key} = {val}"


def param_sort_key(param: str) -> int:
    if "=" in param:
        try:
            return int(param.split("=", 1)[1].strip())
        except ValueError:
            pass
    return 0


def format_duration(ns: float) -> str:
    if ns >= 1_000_000:
        return f"{ns / 1_000_000:.2f} ms"
    if ns >= 1_000:
        return f"{ns / 1_000:.2f} us"
    return f"{ns:.1f} ns"


def format_bytes(b: int | None) -> str:
    if b is None:
        return ""
    if b >= 1024 * 1024:
        return f"{b / (1024 * 1024):.1f} MB GC"
    if b >= 1024:
        return f"{b / 1024:.1f} KB GC"
    return f"{b} B GC"


def load_results(results_dir: Path) -> tuple[dict, dict[str, list[BenchRow]]]:
    json_files = sorted(results_dir.rglob("*-report-full.json"))
    if not json_files:
        raise FileNotFoundError(f"No *-report-full.json files found under {results_dir}")

    host_info: dict = {}
    by_class: dict[str, list[BenchRow]] = {}

    for path in json_files:
        data = json.loads(path.read_text(encoding="utf-8"))
        if not host_info and "HostEnvironmentInfo" in data:
            host_info = data["HostEnvironmentInfo"]

        for bench in data.get("Benchmarks", []):
            stats = bench.get("Statistics")
            if not isinstance(stats, dict):
                continue

            mem = bench.get("Memory") or {}
            alloc = mem.get("BytesAllocatedPerOperation")
            total_ops = mem.get("TotalOperations") or 0
            gen2 = (mem.get("Gen2Collections", 0) * 1000.0 / total_ops) if total_ops else 0.0

            ci = stats.get("ConfidenceInterval") or {}
            raw_error = ci.get("Margin", stats.get("StandardError", 0.0))
            error_ns = float(raw_error) if isinstance(raw_error, (int, float)) else 0.0
            raw_mean = stats.get("Mean", 0.0)
            if not isinstance(raw_mean, (int, float)):
                continue

            row = BenchRow(
                type_name=bench.get("Type", ""),
                method_name=bench.get("Method", ""),
                display_name=(bench.get("MethodTitle") or bench.get("Method", "")).strip("'"),
                parameters=bench.get("Parameters", ""),
                mean_ns=float(raw_mean),
                error_ns=error_ns,
                allocated_bytes=int(alloc) if isinstance(alloc, (int, float)) else None,
                gen2_per_1k=float(gen2),
            )

            bucket = by_class.setdefault(row.type_name, [])
            replaced = False
            for idx, existing in enumerate(bucket):
                if existing.method_name == row.method_name and existing.parameters == row.parameters:
                    bucket[idx] = row
                    replaced = True
                    break
            if not replaced:
                bucket.append(row)

    return host_info, by_class


def style_axes(ax: plt.Axes) -> None:
    ax.set_facecolor(BG_AXES)
    ax.tick_params(colors=TEXT_PRIMARY, labelsize=9.5)
    ax.xaxis.label.set_color(TEXT_MUTED)
    ax.yaxis.label.set_color(TEXT_MUTED)
    ax.title.set_color(TEXT_PRIMARY)
    for spine in ("top", "right"):
        ax.spines[spine].set_visible(False)
    for spine in ("left", "bottom"):
        ax.spines[spine].set_color(GRID_COLOR)
    ax.grid(axis="x", color=GRID_COLOR, linestyle="--", linewidth=0.7, alpha=0.7)
    ax.set_axisbelow(True)


def render_scenario_chart(
    type_name: str,
    rows: list[BenchRow],
    host_info: dict,
    out_dir: Path,
) -> Path:
    _, filename, title = SCENARIO_META.get(type_name, (99, f"{type_name}.png", type_name))
    params = sorted({r.parameters for r in rows}, key=param_sort_key)
    ncols = len(params)

    fig_width = max(12.2, 5.4 * ncols)
    fig_height = 5.8 if len(rows) / max(1, ncols) <= 5 else 6.4
    fig, axes = plt.subplots(1, ncols, figsize=(fig_width, fig_height), squeeze=False)
    fig.patch.set_facecolor(BG_FIGURE)

    for col_idx, param in enumerate(params):
        ax = axes[0][col_idx]
        style_axes(ax)
        group = [r for r in rows if r.parameters == param]
        baseline = next((r for r in group if "Native" in r.method_name), group[0])

        max_ns = max(r.mean_ns for r in group)
        if max_ns >= 1_000_000:
            divisor, unit = 1_000_000.0, "ms"
        elif max_ns >= 1_000:
            divisor, unit = 1_000.0, "us"
        else:
            divisor, unit = 1.0, "ns"

        labels = [SHORT_LABELS.get(r.method_name, r.method_name) for r in group]
        values = [r.mean_ns / divisor for r in group]
        errors = [r.error_ns / divisor for r in group]
        colors = [pick_color(r.method_name) for r in group]

        y_pos = list(range(len(group)))
        bars = ax.barh(
            y_pos,
            values,
            xerr=errors,
            height=0.62,
            color=colors,
            edgecolor="none",
            error_kw={"ecolor": TEXT_MUTED, "elinewidth": 1.1, "capsize": 3},
        )
        ax.set_yticks(y_pos)
        ax.set_yticklabels(labels)
        ax.invert_yaxis()
        ax.set_xlabel(f"Mean Time ({unit})")
        ax.set_title(format_param(param), fontsize=12, fontweight="bold", pad=10)
        ax.set_xlim(0, max(values) * 1.52)

        for bar, r, val in zip(bars, group, values):
            ratio = r.mean_ns / baseline.mean_ns if baseline.mean_ns > 0 else 1.0
            alloc_note = format_bytes(r.allocated_bytes)
            if r is baseline:
                label = f"{format_duration(r.mean_ns)} (1.00x)"
            else:
                label = f"{format_duration(r.mean_ns)} ({ratio:.2f}x)"
            if r.allocated_bytes is not None:
                if r.allocated_bytes == 0 and "Native" in r.method_name:
                    label += "\n0 B GC (off-heap)"
                else:
                    label += f"\n{alloc_note}"

            ax.text(
                val + max(values) * 0.03,
                bar.get_y() + bar.get_height() / 2,
                label,
                va="center",
                ha="left",
                color=TEXT_PRIMARY,
                fontsize=8.4,
                fontweight="normal",
            )

    legend_handles = [
        mpatches.Patch(color=COLOR_NATIVE, label="Modern NativeMemory (Baseline)"),
        mpatches.Patch(color=COLOR_STACK, label="stackalloc + Span<byte>"),
        mpatches.Patch(color=COLOR_POOLED, label="ArrayPool / MemoryPool / CommunityToolkit"),
        mpatches.Patch(color=COLOR_UNINIT_GC, label="GC Uninitialized / Zero-Copy Stream"),
        mpatches.Patch(color=COLOR_NAIVE_GC, label="Standard / Naive Managed Alloc"),
    ]
    legend_cols = 3 if ncols <= 2 else 5
    fig.legend(
        handles=legend_handles,
        loc="upper center",
        bbox_to_anchor=(0.5, 0.915),
        ncol=legend_cols,
        frameon=False,
        labelcolor=TEXT_PRIMARY,
        fontsize=8.8,
    )

    fig.suptitle(title, color=TEXT_PRIMARY, fontsize=13.5, fontweight="bold", y=0.975)

    footer = build_footer(host_info)
    fig.text(0.5, 0.015, footer, ha="center", va="bottom", color=TEXT_MUTED, fontsize=8.0)
    top_margin = 0.82 if ncols <= 2 else 0.86
    fig.tight_layout(rect=(0.01, 0.04, 0.99, top_margin))

    out_path = out_dir / filename
    fig.savefig(out_path, dpi=180, facecolor=BG_FIGURE)
    plt.close(fig)
    return out_path


def render_overview_chart(by_class: dict[str, list[BenchRow]], host_info: dict, out_dir: Path) -> Path:
    """Render a single Discord-friendly hero chart comparing representative ratios vs NativeMemory = 1.00x."""
    picks: list[tuple[str, str | None, str]] = [
        ("SmallTempBufferBenchmarks", "Size=32", "1. Small Temp (32 B)"),
        ("LargeTransientBufferBenchmarks", "Size=1048576", "2. Large Transient (1 MB)"),
        ("LargeTransientBufferBenchmarks", "Size=16777216", "3. Huge Transient (16 MB)"),
        ("OwnedReturnBufferBenchmarks", "Size=1048576", "4. Owned Return (1 MB)"),
        ("GrowingStreamBenchmarks", "TotalSize=4194304", "5. Growing Stream (4 MB)"),
        ("BatchSmallBuffersBenchmarks", None, "6. 500 Small Buffers Batch"),
    ]

    available: list[tuple[str, str, str]] = []
    for t, p, label in picks:
        if t not in by_class:
            continue
        if p is None:
            resolved_param = by_class[t][0].parameters
            available.append((t, resolved_param, label))
        elif any(r.parameters == p for r in by_class[t]):
            available.append((t, p, label))
    if not available:
        raise RuntimeError("No matching benchmark cases found for summary overview chart.")

    rows_grid = 2
    cols_grid = 3
    fig, axes = plt.subplots(rows_grid, cols_grid, figsize=(16.5, 9.4))
    fig.patch.set_facecolor(BG_FIGURE)

    for idx, (type_name, param, subtitle) in enumerate(available[:6]):
        ax = axes[idx // cols_grid][idx % cols_grid]
        style_axes(ax)
        group = [r for r in by_class[type_name] if r.parameters == param]
        baseline = next((r for r in group if "Native" in r.method_name), group[0])

        ratios = [r.mean_ns / baseline.mean_ns for r in group]
        labels = [SHORT_LABELS.get(r.method_name, r.method_name).replace("\n", " ") for r in group]
        colors = [pick_color(r.method_name) for r in group]

        y_pos = list(range(len(group)))
        bars = ax.barh(y_pos, ratios, height=0.6, color=colors)
        ax.axvline(1.0, color=COLOR_NATIVE, linestyle=":", linewidth=1.3, alpha=0.9)
        ax.set_yticks(y_pos)
        ax.set_yticklabels(labels, fontsize=8.4)
        ax.invert_yaxis()
        ax.set_title(subtitle, fontsize=11.5, fontweight="bold", pad=8)
        ax.set_xlabel("Relative Time vs Native (1.00x = baseline)", fontsize=8.5)
        ax.set_xlim(0, max(ratios) * 1.48)

        for bar, r, ratio in zip(bars, group, ratios):
            ax.text(
                ratio + max(ratios) * 0.025,
                bar.get_y() + bar.get_height() / 2,
                f"{ratio:.2f}x ({format_duration(r.mean_ns)})",
                va="center",
                ha="left",
                color=TEXT_PRIMARY,
                fontsize=8.2,
                fontweight="bold" if ratio < 0.95 else "normal",
            )

    for idx in range(len(available), rows_grid * cols_grid):
        axes[idx // cols_grid][idx % cols_grid].set_visible(False)

    legend_handles = [
        mpatches.Patch(color=COLOR_NATIVE, label="Modern NativeMemory Baseline (1.00x)"),
        mpatches.Patch(color=COLOR_STACK, label="stackalloc + Span<byte>"),
        mpatches.Patch(color=COLOR_POOLED, label="ArrayPool / MemoryPool / CommunityToolkit"),
        mpatches.Patch(color=COLOR_UNINIT_GC, label="GC Uninitialized / Zero-Copy Stream"),
        mpatches.Patch(color=COLOR_NAIVE_GC, label="Standard / Naive Managed Alloc"),
    ]
    fig.legend(
        handles=legend_handles,
        loc="upper center",
        bbox_to_anchor=(0.5, 0.935),
        ncol=5,
        frameon=False,
        labelcolor=TEXT_PRIMARY,
        fontsize=9.2,
    )
    fig.suptitle(
        ".NET 11 Buffer Benchmark Summary — Modern NativeMemory vs Safe Managed & Pooled Patterns",
        color=TEXT_PRIMARY,
        fontsize=15.5,
        fontweight="bold",
        y=0.978,
    )
    fig.text(0.5, 0.012, build_footer(host_info), ha="center", va="bottom", color=TEXT_MUTED, fontsize=8.8)
    fig.tight_layout(rect=(0.01, 0.035, 0.99, 0.90))

    out_path = out_dir / "00_summary_overview.png"
    fig.savefig(out_path, dpi=180, facecolor=BG_FIGURE)
    plt.close(fig)
    return out_path


def build_footer(host_info: dict) -> str:
    os_ver = host_info.get("OsVersion", "Unknown OS")
    cpu = host_info.get("ProcessorName", "Unknown CPU")
    rt = host_info.get("RuntimeVersion", ".NET 11")
    bdn = host_info.get("BenchmarkDotNetVersion", "BenchmarkDotNet")
    return f"Measured with BenchmarkDotNet {bdn} | {rt} | {cpu} | {os_ver} | Lower bars are faster"


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate PNG charts from BenchmarkDotNet JSON results.")
    parser.add_argument("--results", default="BenchmarkDotNet.Artifacts/results", help="Path to BDN results directory")
    parser.add_argument("--out", default="docs/charts", help="Output directory for PNG charts")
    args = parser.parse_args()

    results_dir = Path(args.results)
    out_dir = Path(args.out)
    out_dir.mkdir(parents=True, exist_ok=True)

    host_info, by_class = load_results(results_dir)
    written: list[Path] = []

    for type_name in sorted(by_class.keys(), key=lambda t: SCENARIO_META.get(t, (99, "", ""))[0]):
        written.append(render_scenario_chart(type_name, by_class[type_name], host_info, out_dir))

    written.insert(0, render_overview_chart(by_class, host_info, out_dir))

    for p in written:
        print(f"Wrote {p}")


if __name__ == "__main__":
    main()
