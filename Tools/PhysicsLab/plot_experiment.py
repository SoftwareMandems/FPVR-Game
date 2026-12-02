"""Turn a complete PhysicsLab CSV export into 300 DPI figures and repeatability statistics."""

import argparse
import csv
from dataclasses import dataclass, field
import math
from pathlib import Path
import re
import statistics
import sys


@dataclass
class Series:
    label: str
    is_reference: bool
    x: list[float] = field(default_factory=list)
    y: list[float] = field(default_factory=list)


@dataclass
class Plot:
    title: str
    x_axis: str
    y_axis: str
    metric_names: set[str]
    series: dict[int, Series] = field(default_factory=dict)


def read_rows(path, required_columns):
    with path.open(encoding="utf-8-sig", newline="") as source:
        reader = csv.DictReader(source)
        missing = set(required_columns) - set(reader.fieldnames or [])
        if missing:
            raise ValueError(f"{path.name} is missing columns {', '.join(sorted(missing))}")
        yield from reader


def read_plots(path):
    plots = {}
    required = ("plot_id", "title", "x_axis", "y_axis", "metric_names", "series_id", "series", "is_reference", "x", "y")
    for row in read_rows(path, required):
        plot_id = int(row["plot_id"])
        if plot_id not in plots:
            metrics = {name for name in row["metric_names"].split("|") if name}
            plots[plot_id] = Plot(row["title"], row["x_axis"], row["y_axis"], metrics)
        series = plots[plot_id].series
        series_id = int(row["series_id"])
        if series_id not in series:
            series[series_id] = Series(row["series"], row["is_reference"].casefold() == "true")
        x = number(row["x"])
        y = number(row["y"])
        if x is not None and y is not None:
            series[series_id].x.append(x)
            series[series_id].y.append(y)
    return plots


def number(value):
    if value is None or not value.strip():
        return None
    result = float(value)
    return result if math.isfinite(result) else None


def mean(values):
    return statistics.fmean(values) if values else None


def metric_summary(path):
    required = ("trial_number", "condition", "metric", "unit", "actual", "reference", "rmse", "tolerance", "trial_status")
    groups = {}
    for row in read_rows(path, required):
        if not row["metric"]:
            continue
        key = (row["condition"], row["metric"], row["unit"])
        groups.setdefault(key, []).append(row)

    for (condition, metric, unit), rows in groups.items():
        measured, references, absolute, relative, rmses, tolerances = ([] for _ in range(6))
        for row in rows:
            actual = number(row["actual"])
            reference = number(row["reference"])
            if actual is not None:
                measured.append(actual)
            if reference is not None:
                references.append(reference)
            if actual is not None and reference is not None:
                error = abs(actual - reference)
                absolute.append(error)
                if abs(reference) > 1e-9:
                    relative.append(100 * error / abs(reference))
            rmse = number(row["rmse"])
            if rmse is not None:
                rmses.append(rmse)
            tolerance = number(row["tolerance"])
            if tolerance is not None:
                tolerances.append(tolerance)
        yield {
            "condition": condition,
            "metric": metric,
            "unit": unit,
            "trials_recorded": len({row["trial_number"] for row in rows}),
            "trials_measured": len(measured),
            "mean_actual": mean(measured),
            "sample_std_dev": statistics.stdev(measured) if len(measured) > 1 else None,
            "minimum_actual": min(measured, default=None),
            "maximum_actual": max(measured, default=None),
            "mean_reference": mean(references),
            "mean_absolute_error": mean(absolute),
            "mean_percent_error": mean(relative),
            "mean_reported_rmse": mean(rmses),
            "minimum_tolerance": min(tolerances, default=None),
            "maximum_tolerance": max(tolerances, default=None),
            "trial_statuses": " / ".join(sorted({row["trial_status"] for row in rows})),
        }


METRIC_COLUMNS = (
    "condition", "metric", "unit", "trials_recorded", "trials_measured", "mean_actual", "sample_std_dev",
    "minimum_actual", "maximum_actual", "mean_reference", "mean_absolute_error", "mean_percent_error",
    "mean_reported_rmse", "minimum_tolerance", "maximum_tolerance", "trial_statuses",
)


def write_metrics(path, metrics):
    with path.open("w", encoding="utf-8", newline="") as destination:
        writer = csv.DictWriter(destination, fieldnames=METRIC_COLUMNS)
        writer.writeheader()
        writer.writerows(metrics)


def chart_notes(plot, metrics):
    notes = []
    for metric_name in sorted(plot.metric_names):
        matching = [row for row in metrics if row["metric"] == metric_name]
        if not matching:
            continue
        unit = matching[0]["unit"]
        error = [row["mean_absolute_error"] for row in matching if row["mean_absolute_error"] is not None]
        rmse = [row["mean_reported_rmse"] for row in matching if row["mean_reported_rmse"] is not None]
        tolerance = [row["minimum_tolerance"] for row in matching if row["minimum_tolerance"] is not None]
        values = [row["mean_actual"] for row in matching if row["mean_actual"] is not None]
        details = []
        if error:
            details.append(f"mean |error| {mean(error):.4g} {unit}")
        if rmse:
            details.append(f"mean trial RMSE {mean(rmse):.4g} {unit}")
        if tolerance:
            highest = max(row["maximum_tolerance"] for row in matching if row["maximum_tolerance"] is not None)
            lowest = min(tolerance)
            limits = f"{lowest:.4g}" if lowest == highest else f"{lowest:.4g}–{highest:.4g}"
            details.append(f"provisional tolerance {limits} {unit}")
        if values and not (error or rmse):
            details.insert(0, f"mean {mean(values):.4g} {unit}")
        if details:
            notes.append(f"{metric_name}  ·  " + "  ·  ".join(details))
    return notes


def write_figures(plots, metrics, destination, summary):
    try:
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt
    except ImportError as error:
        raise ValueError("Install matplotlib with 'python -m pip install matplotlib'.") from error

    palette = ("#0072B2", "#D55E00", "#009E73", "#CC79A7", "#E69F00", "#56B4E9")
    written = 0
    for plot_id, plot in sorted(plots.items()):
        series = [line for line in plot.series.values() if line.x]
        if not series:
            continue
        measured = [line.label for line in series if not line.is_reference]
        condition_metrics = [row for row in metrics if row["condition"] in measured]
        notes = chart_notes(plot, condition_metrics or metrics)
        fig, ax = plt.subplots(figsize=(9, 5.1 + .24 * len(notes)), layout="constrained")
        fig.suptitle(plot.title, fontsize=15, fontweight="bold", color="#172737")
        ax.set(xlabel=plot.x_axis, ylabel=plot.y_axis)
        ax.spines[["top", "right"]].set_visible(False)
        ax.grid(color="#ccd6dc", linewidth=.55, alpha=.75)
        ax.set_axisbelow(True)
        measured_colors = {label: palette[index % len(palette)] for index, label in enumerate(measured)}
        for line in series:
            color = "#343b42" if line.is_reference else measured_colors[line.label]
            marker = "o" if len(line.x) <= 12 else None
            ax.plot(line.x, line.y, label=line.label, color=color, linewidth=1.65,
                    linestyle="--" if line.is_reference else "-", marker=marker, markersize=4)
        ax.legend(frameon=True, edgecolor="#d8e0e6", framealpha=.94, fontsize=8, loc="best")
        experiment = summary.get("experiment_name", summary.get("experiment_id", "Experiment"))
        subtitle = f"FPVR PhysicsLab  ·  {experiment}  ·  {summary.get('trial_count', '?')} run trials  ·  {summary.get('status', 'NOT EVALUATED')}"
        context = "\n".join(notes + [subtitle + "  ·  Simulated measurements"])
        ax.text(0, -.16, context, transform=ax.transAxes, fontsize=8, color="#465b6e", va="top")
        slug = re.sub(r"[^a-z0-9]+", "-", plot.title.casefold()).strip("-") or "plot"
        fig.savefig(destination / f"{plot_id:02d}-{slug}.png", dpi=300, facecolor="white", bbox_inches="tight")
        plt.close(fig)
        written += 1
    return written


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("export", type=Path, help="directory containing the completed PhysicsLab CSV export")
    parser.add_argument("--out", type=Path, help="output directory (default is figures inside the export)")
    args = parser.parse_args()
    try:
        summary = {row["key"]: row["value"] for row in read_rows(args.export / "summary.csv", ("key", "value"))}
        if summary.get("schema_version") != "1":
            raise ValueError("Unsupported PhysicsLab CSV schema version.")
        plots = read_plots(args.export / "plots.csv")
        metrics = list(metric_summary(args.export / "trials.csv"))
        destination = args.out or args.export / "figures"
        destination.mkdir(parents=True, exist_ok=True)
        written = write_figures(plots, metrics, destination, summary)
        write_metrics(destination / "analysis_metrics.csv", metrics)
    except (OSError, ValueError, csv.Error) as error:
        print(f"PhysicsLab analysis failed: {error}", file=sys.stderr)
        return 1
    print(f"Wrote {written} PNG figure(s) and {len(metrics)} metric summaries to {destination}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
