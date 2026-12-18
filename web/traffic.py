"""Summarize Azure FunctionHits. Optional GA4 totals are for the same calendar day."""
import argparse
import json
import subprocess
from collections import Counter
from datetime import date, datetime, time, timedelta, timezone
from zoneinfo import ZoneInfo


def period(day):
    if day is None:
        return ["--offset", "24h"]
    local = ZoneInfo("Europe/Belgrade")
    start = datetime.combine(day, time.min, tzinfo=local)
    end = start + timedelta(days=1)
    if end > datetime.now(local):
        raise ValueError("Choose a completed day in the GA4 reporting timezone.")
    def utc(value):
        return value.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return ["--start-time", utc(start), "--end-time", utc(end)]


def hourly_counts(metrics):
    counts = Counter()
    for series in metrics["value"][0]["timeseries"]:
        for point in series["data"]:
            if point.get("total") is not None:
                hour = point["timeStamp"][:13].replace("T", " ") + ":00"
                counts[hour] += int(point["total"])
    return counts


def estimate(loads, users, views):
    if not 0 < users <= views <= loads:
        raise ValueError("Check that GA4 users and page views cover the same site and day as Azure.")
    return round(loads * users / views)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("resource")
    parser.add_argument("--day", type=date.fromisoformat, help="YYYY-MM-DD in Europe/Belgrade")
    parser.add_argument("--ga4", type=int, nargs=2, metavar=("TOTAL_USERS", "VIEWS"))
    args = parser.parse_args()
    if args.ga4 and not args.day:
        parser.error("--ga4 requires --day so the reporting windows match")
    try:
        window = period(args.day)
        raw = subprocess.check_output([
            "az", "monitor", "metrics", "list", "--resource", args.resource,
            "--subscription", args.resource.split("/")[2], "--metric", "FunctionHits",
            "--aggregation", "Total", "--interval", "PT5M", *window, "-o", "json",
        ])
        counts = hourly_counts(json.loads(raw))
        if not counts:
            parser.error("Azure has no FunctionHits samples yet.")
        for hour, total in sorted(counts.items()):
            print(hour, "UTC", total)
        loads = sum(counts.values())
        print("Page loads", args.day or "last 24 hours", loads)
        if args.ga4:
            print("Estimated daily visitors (extrapolated)", estimate(loads, *args.ga4))
            print("Assumes the same views per visitor as in the consenting sample. Bots can inflate this.")
    except ValueError as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
