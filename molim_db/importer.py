"""Import a library folder tree into a LibraryStore.

The library itself is only read: no file or folder is written, moved or
renamed. Running the import again updates the database instead of adding
duplicates.
"""

from __future__ import annotations

import os
from collections import Counter
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Iterable, Iterator

from molim_db.store import LibraryStore
from molim_db.text_files import (
    FILM_PREFIX,
    SERIES_PREFIX,
    TextFileError,
    TitleRecord,
    read_title_file,
)

PROGRESS_EVERY = 100


@dataclass
class ImportReport:
    files: int = 0
    # Outcomes per kind: added, updated, unchanged, kept.
    titles: dict[str, Counter] = field(
        default_factory=lambda: {"movie": Counter(), "series": Counter()})
    without_id: list[str] = field(default_factory=list)
    errors: list[tuple[str, str]] = field(default_factory=list)
    removed_locations: int = 0


def import_library(
    store: LibraryStore,
    roots: Iterable[Path | str],
    progress: Callable[[str], None] = lambda message: None,
) -> ImportReport:
    """Read every data file under *roots* and commit the result to *store*.

    A file that cannot be read is reported in the result and skipped; what
    the database already knows about it stays.
    """
    report = ImportReport()
    root_paths = [os.path.abspath(root) for root in roots]
    for root in root_paths:
        if not os.path.isdir(root):
            raise NotADirectoryError(f"not a folder: {root}")

    seen: set[str] = set()           # every data file found, readable or not
    unreadable: list[str] = []       # folders that could not be listed
    found_in: Counter = Counter()    # data files per root
    copies: dict[tuple, list[tuple[TitleRecord, str]]] = {}

    def folder_error(exc: OSError) -> None:
        unreadable.append(os.path.abspath(exc.filename))
        report.errors.append((exc.filename, exc.strerror or str(exc)))

    for root in root_paths:
        progress(f"Reading {root}")
        for path in _data_files(root, folder_error):
            found_in[root] += 1
            if os.path.normcase(path) in seen:
                continue  # overlapping roots
            seen.add(os.path.normcase(path))
            report.files += 1
            if report.files % PROGRESS_EVERY == 0:
                progress(f"  {report.files} files read")
            try:
                record = read_title_file(Path(path))
            except (OSError, TextFileError) as exc:
                report.errors.append((path, str(exc)))
                continue
            if record.imdb_id is None:
                report.without_id.append(path)
            identity = record.imdb_id or (record.name, record.year)
            copies.setdefault((record.kind, identity), []).append((record, path))

    # The same title is often in several folders (director, actor, decade).
    # Store the most recently saved copy once, with every location. Titles
    # with an ID go first so that copies without one can join them.
    # Known paths are matched like the file system does, so "z:\" and "Z:\"
    # give one location on Windows.
    known = {
        kind: {os.path.normcase(path): path for path in store.locations(kind)}
        for kind in ("movie", "series")
    }
    for (kind, _), group in sorted(
            copies.items(), key=lambda item: item[1][0][0].imdb_id is None):
        newest, _ = max(group, key=lambda copy: (copy[0].saved_on or "", copy[1]))
        title_id, outcome = store.save_title(newest)
        report.titles[kind][outcome] += 1
        for _, path in group:
            path = known[kind].get(os.path.normcase(path), path)
            store.save_location(kind, title_id, path, os.path.dirname(path))

    # Forget locations that are gone, for example after a folder was renamed.
    # A root without any data file is more likely an unmounted drive.
    scanned = [root for root in root_paths if found_in[root]]
    for kind in ("movie", "series"):
        gone = [
            path for path in store.locations(kind)
            if os.path.normcase(path) not in seen
            and any(_is_inside(path, root) for root in scanned)
            and not any(_is_inside(path, folder) for folder in unreadable)
        ]
        store.remove_locations(kind, gone)
        report.removed_locations += len(gone)

    store.remove_unused_names()
    store.commit()
    return report


def _data_files(root: str, on_error: Callable[[OSError], None]) -> Iterator[str]:
    for folder, subfolders, names in os.walk(root, onerror=on_error):
        subfolders.sort()
        for name in sorted(names):
            if name.endswith(".txt") and name.startswith((FILM_PREFIX, SERIES_PREFIX)):
                yield os.path.join(folder, name)


def _is_inside(path: str, folder: str) -> bool:
    # rstrip: the root of a drive ("Z:\") already ends with a separator.
    prefix = os.path.normcase(folder).rstrip(os.sep) + os.sep
    return os.path.normcase(path).startswith(prefix)
