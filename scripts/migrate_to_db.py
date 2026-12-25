"""Import MoLiM's text files into a SQLite library database (MoLiM-b3r).

    python scripts/migrate_to_db.py --db molim.db "Z:\\Movies\\FILMOVI"

Reads 'Film data - *.txt', 'Series data - *.txt' and 'Season N.txt' in all
subfolders. The library folders are only read, never changed. Run it again
at any time to bring the database up to date.
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from molim_db import ImportReport, LibraryStore, StoreError, import_library  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Import MoLiM text files into a SQLite database. "
                    "The library folders are only read.")
    parser.add_argument("folders", nargs="+", help="library folders to scan, with subfolders")
    parser.add_argument("--db", default="molim.db", help="database file (default: %(default)s)")
    args = parser.parse_args(argv)

    # Names outside the console code page must not stop the import.
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(errors="replace")

    for folder in args.folders:
        if not Path(folder).is_dir():
            print(f"ERROR: not a folder: {folder}", file=sys.stderr)
            return 2
    try:
        with LibraryStore(args.db) as store:
            report = import_library(store, args.folders, progress=print)
    except StoreError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 2
    print_report(report, args.db)
    return 1 if report.errors else 0


def print_report(report: ImportReport, db_path: str) -> None:
    print(f"\n{report.files} data files read into {db_path}")
    for label, kind in (("Movies", "movie"), ("Series", "series")):
        counts = report.titles[kind]
        print(f"{label}: {counts['added']} added, {counts['updated']} updated, "
              f"{counts['unchanged']} unchanged, "
              f"{counts['kept']} kept (database has better data)")
    if report.removed_locations:
        print(f"{report.removed_locations} old locations removed from the database")
    if report.without_id:
        print(f"\n{len(report.without_id)} files without an IMDb ID, matched by name and year:")
        for path in report.without_id:
            print(f"  {path}")
    if report.errors:
        print(f"\n{len(report.errors)} problems, not imported:")
        for path, reason in report.errors:
            print(f"  {path}: {reason}")


if __name__ == "__main__":
    raise SystemExit(main())
