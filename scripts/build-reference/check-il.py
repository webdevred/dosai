"""Checks call rows against the IL of the build: does the statement a row sits in call that method?

Usage: check-il.py <il-calls.tsv> <calls.tsv, or a dosai methods JSON> <project dir relative to the scan root, or .>
A row and an IL call are compared on the declaring type's simple name, the method name and the parameter count,
within the innermost sequence point whose span holds the row's position."""

from __future__ import annotations

import collections
import json
import pathlib
import re
import sys

CALL_ROW_KINDS = frozenset({"SourceRoslynDirect", "SourceCandidate", "SourceUnresolved"})
KEYWORDS = {
    "bool": "Boolean", "byte": "Byte", "char": "Char", "decimal": "Decimal", "double": "Double", "float": "Single",
    "int": "Int32", "long": "Int64", "nint": "IntPtr", "nuint": "UIntPtr", "object": "Object", "sbyte": "SByte",
    "short": "Int16", "string": "String", "uint": "UInt32", "ulong": "UInt64", "ushort": "UInt16",
}

Loose = tuple[str, str, int]
Span = tuple[str, int, int, int, int]


def _without_generic_arguments(text: str) -> str:
    previous = None
    while previous != text:
        previous = text
        text = re.sub(r"<[^<>]*>", "", text)
    return text


def _parameter_count(parameters: str) -> int:
    if not parameters.strip():
        return 0
    depth = 0
    count = 1
    for character in parameters:
        if character in "<[(":
            depth += 1
        elif character in ">])":
            depth -= 1
        elif character == "," and depth == 0:
            count += 1
    return count


def _loose(signature: str) -> Loose:
    signature = re.sub(r"\):.*$", ")", signature)
    head, _, rest = signature.partition("(")
    parameters = rest.rsplit(")", 1)[0]
    if head.endswith("..ctor"):
        type_part, name = head[: -len("..ctor")], ".ctor"
    else:
        type_part, _, name = head.rpartition(".")
    simple = _without_generic_arguments(type_part).split(".")[-1]
    return KEYWORDS.get(simple, simple), name, _parameter_count(parameters)


def _relative(project: str, file: str) -> str:
    return str(pathlib.PurePosixPath(project, file.replace("\\", "/"))).removeprefix("./")


def _il(path: pathlib.Path, project: str) -> dict[Span, collections.Counter[Loose]]:
    spans: dict[Span, collections.Counter[Loose]] = collections.defaultdict(collections.Counter)
    for line in path.read_text(encoding="utf-8").split("\n"):
        if not line:
            continue
        file, start_line, start_column, end_line, end_column, _, type_name, name, parameters = line.split("\t")
        span = (_relative(project, file), int(start_line), int(start_column), int(end_line), int(end_column))
        spans[span][(type_name, name, int(parameters))] += 1
    return spans


def _rows(path: pathlib.Path, project: str) -> list[tuple[str, int, int, str]]:
    if path.suffix == ".json":
        calls = json.loads(path.read_text(encoding="utf-8"))["MethodCalls"]
        return [
            (call["Path"].replace("\\", "/"), call["LineNumber"], call["ColumnNumber"], call["TargetId"])
            for call in calls
            if call["EvidenceKind"] in CALL_ROW_KINDS
        ]
    rows = []
    for line in path.read_text(encoding="utf-8").split("\n"):
        if not line:
            continue
        file, number, column, kind, target = line.split("\t")[:5]
        if kind == "call":
            rows.append((_relative(project, file), int(number), int(column), target))
    return rows


def _innermost(spans_by_file: dict[str, list[Span]], file: str, line: int, column: int) -> Span | None:
    holding = [
        span for span in spans_by_file.get(file, [])
        if (span[1], span[2]) <= (line, column) < (span[3], span[4])
    ]
    if not holding:
        return None
    return max(holding, key=lambda span: (span[1], span[2], -span[3], -span[4]))


def main() -> int:
    project = sys.argv[3]
    il = _il(pathlib.Path(sys.argv[1]), project)
    documents = {span[0] for span in il}
    rows = [row for row in _rows(pathlib.Path(sys.argv[2]), project) if row[0] in documents]
    files = {row[0] for row in rows}
    spans_by_file: dict[str, list[Span]] = collections.defaultdict(list)
    for span in il:
        if span[0] in files:
            spans_by_file[span[0]].append(span)

    grouped: dict[Span, list[tuple[Loose, tuple[str, int, int, str]]]] = collections.defaultdict(list)
    outside = []
    for row in rows:
        span = _innermost(spans_by_file, row[0], row[1], row[2])
        if span is None:
            outside.append(row)
        else:
            grouped[span].append((_loose(row[3]), row))

    without_call = []
    il_left: collections.Counter[Loose] = collections.Counter()
    for span, members in grouped.items():
        wanted = collections.Counter(loose for loose, _ in members)
        missing = wanted - il[span]
        il_left += il[span] - wanted
        for loose, count in missing.items():
            matching = [row for key, row in members if key == loose]
            without_call.append((span, loose, count, matching))

    print(f"rows: {len(rows)}, under a sequence point: {len(rows) - len(outside)}, under none: {len(outside)}")
    missing_in_statement = sum(item[2] for item in without_call)
    print(f"rows with no IL call behind them: {missing_in_statement + len(outside)} "
          f"({missing_in_statement} in a statement without that call, {len(outside)} under no sequence point)")
    print(f"rows whose statement has no IL call to that method: {missing_in_statement}")
    for span, loose, count, matching in sorted(without_call):
        print(f"  {count} x {loose[0]}.{loose[1]}/{loose[2]} in {span[0]} {span[1]}:{span[2]}-{span[3]}:{span[4]}; rows at",
              ", ".join(f"{row[1]}:{row[2]}" for row in matching))
    for row in sorted(outside):
        print("  under no sequence point:", *row)
    print(f"IL calls in those statements that no row names: {il_left.total()}; the most common:")
    for (type_name, name, parameters), count in il_left.most_common(25):
        print(f"  {count} x {type_name}.{name}/{parameters}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
