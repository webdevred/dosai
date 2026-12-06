"""Compares dosai's source MethodCalls rows of one project with the calls a compilation of its build inputs binds (list-calls.cs output).

Usage: compare.py <calls.tsv> <dosai methods JSON> <project dir relative to the scan root, or .> [<base methods JSON>]
Prints the counts per evidence kind and every row that is not in both lists. With a base report, also every build
call one of the two reports gets right and the other does not."""

from __future__ import annotations

import collections
import json
import pathlib
import re
import sys

CALL_ROW_KINDS = ("SourceRoslynDirect", "SourceCandidate", "SourceUnresolved")
DOSAI_RUNTIME_FRAMEWORK = "framework:Microsoft.NETCore.App@11."

Key = tuple[str, int, int, str]


def _normalised(target: str) -> str:
    signature = re.sub(r"\):.*$", ")", target)
    return re.sub(r"\s", "", signature)


def _relative(project: str, file: str) -> str:
    return str(pathlib.PurePosixPath(project, file.replace("\\", "/"))).removeprefix("./")


def _reference(path: pathlib.Path, project: str) -> tuple[dict[str, collections.Counter[Key]], dict[Key, tuple[str, str]]]:
    rows: dict[str, collections.Counter[Key]] = collections.defaultdict(collections.Counter)
    origins: dict[Key, tuple[str, str]] = {}
    for line in path.read_text(encoding="utf-8").split("\n"):
        if not line:
            continue
        file, number, column, kind, target, assembly, origin = line.split("\t")
        key = (_relative(project, file), int(number), int(column), _normalised(target))
        rows[kind][key] += 1
        origins.setdefault(key, (origin, assembly))
    return rows, origins


def _dosai(path: pathlib.Path, files: set[str]) -> tuple[dict[str, collections.Counter[Key]], dict[Key, set[str]], dict[Key, set[str]]]:
    rows: dict[str, collections.Counter[Key]] = collections.defaultdict(collections.Counter)
    purls: dict[Key, set[str]] = collections.defaultdict(set)
    assemblies: dict[Key, set[str]] = collections.defaultdict(set)
    for call in json.loads(path.read_text(encoding="utf-8"))["MethodCalls"]:
        relative = call["Path"].replace("\\", "/")
        if relative not in files:
            continue
        key = (relative, call["LineNumber"], call["ColumnNumber"], _normalised(call["TargetId"]))
        rows[call["EvidenceKind"]][key] += 1
        if call["EvidenceKind"] in CALL_ROW_KINDS:
            purls[key].add(call.get("Purl") or "")
            assemblies[key].add((call.get("Assembly") or "").split(",")[0])
    return rows, purls, assemblies


def _print_assembly_comparison(matched: collections.Counter[Key], origins: dict[Key, tuple[str, str]],
                               assemblies: dict[Key, set[str]]) -> None:
    checked = 0
    differing = []
    for key, count in matched.items():
        origin, expected = origins[key]
        if origin == "source" or origin.startswith("project:"):
            continue
        checked += count
        found = assemblies.get(key, set())
        on_dosai_runtime = origin.startswith(DOSAI_RUNTIME_FRAMEWORK) and any(name.startswith("System.Private.") for name in found)
        same = expected in found or on_dosai_runtime
        if not same:
            differing.extend([(key, expected, sorted(found))] * count)
    print(f"matched calls into a referenced assembly: {checked}, bound to the build's assembly: {checked - len(differing)} "
          "(on dosai's own major, System.Private.* counted as the reference pack's assembly)")
    for key, expected, found in sorted(differing):
        print("  bound to another assembly:", *key, "build:", expected, "dosai:", found)


def _print_purl_comparison(matched: collections.Counter[Key], origins: dict[Key, str],
                           purls: dict[Key, set[str]]) -> None:
    package_calls = 0
    differing = []
    elsewhere: dict[str, collections.Counter[str]] = collections.defaultdict(collections.Counter)
    for key, count in matched.items():
        origin = origins[key][0]
        found = purls.get(key, set())
        if origin.startswith("nuget:"):
            package_calls += count
            package_id, _, version = origin.removeprefix("nuget:").rpartition("@")
            expected = f"pkg:nuget/{package_id}@{version}"
            if not any(purl.lower() == expected.lower() for purl in found):
                differing.extend([(key, expected, sorted(found))] * count)
        else:
            elsewhere[origin.split(":")[0]][",".join(sorted(purl or "no purl" for purl in found))] += count
    print(f"matched calls into a NuGet package: {package_calls}, dosai's purl is that package and version on "
          f"{package_calls - len(differing)}")
    for key, expected, found in sorted(differing):
        print("  purl differs:", *key, "build:", expected, "dosai:", found or "no purl")
    for kind, found in sorted(elsewhere.items()):
        print(f"matched calls into {kind}: {found.total()}, dosai's purls:",
              "; ".join(f"{purl} {count}" for purl, count in found.most_common(6)))


def _print_rows(label: str, rows: collections.Counter[Key]) -> None:
    for key in sorted(rows.elements()):
        print(f"  {label}:", *key)


def _matched_calls(calls: collections.Counter[Key], dosai: dict[str, collections.Counter[Key]]) -> collections.Counter[Key]:
    rows: collections.Counter[Key] = collections.Counter()
    for kind in CALL_ROW_KINDS:
        rows += dosai.get(kind, collections.Counter())
    return calls & rows


def _print_base_comparison(calls: collections.Counter[Key], head: dict[str, collections.Counter[Key]],
                           base: dict[str, collections.Counter[Key]]) -> None:
    head_matched = _matched_calls(calls, head)
    base_matched = _matched_calls(calls, base)
    print(f"against the base: {base_matched.total()} build calls right on the base, {head_matched.total()} on this one")
    _print_rows("right on the base, not on this one", base_matched - head_matched)
    _print_rows("right on this one, not on the base", head_matched - base_matched)


def main() -> int:
    reference, origins = _reference(pathlib.Path(sys.argv[1]), sys.argv[3])
    if not reference["call"]:
        print("the reference lists no call: nothing to compare", file=sys.stderr)
        return 2
    files = {key[0] for kind_rows in reference.values() for key in kind_rows}
    dosai, purls, assemblies = _dosai(pathlib.Path(sys.argv[2]), files)
    if len(sys.argv) > 4:
        _print_base_comparison(reference["call"], dosai, _dosai(pathlib.Path(sys.argv[4]), files)[0])
    _print_assembly_comparison(_matched_calls(reference["call"], dosai), origins, assemblies)
    _print_purl_comparison(_matched_calls(reference["call"], dosai), origins, purls)

    calls = reference["call"]
    expression_tree = reference["expression-tree"]
    remaining_reference = calls.copy()
    remaining_expression_tree = expression_tree.copy()
    matched_by_kind: dict[str, int] = {}
    unmatched_by_kind: dict[str, collections.Counter[Key]] = {}
    expression_tree_by_kind: dict[str, int] = {}
    for kind in CALL_ROW_KINDS:
        rows = dosai.get(kind, collections.Counter())
        matched = remaining_reference & rows
        remaining_reference -= matched
        rest = rows - matched
        in_expression_tree = remaining_expression_tree & rest
        remaining_expression_tree -= in_expression_tree
        matched_by_kind[kind] = matched.total()
        expression_tree_by_kind[kind] = in_expression_tree.total()
        unmatched_by_kind[kind] = rest - in_expression_tree

    matched_total = sum(matched_by_kind.values())
    dosai_call_rows = sum(dosai.get(kind, collections.Counter()).total() for kind in CALL_ROW_KINDS)
    expression_tree_listed = sum(expression_tree_by_kind.values())
    compared_dosai_rows = dosai_call_rows - expression_tree_listed
    print(f"reference: {calls.total()} calls, {expression_tree.total()} more inside lambdas converted to expression trees")
    print(f"dosai call rows ({', '.join(CALL_ROW_KINDS)}): {dosai_call_rows}, "
          f"of them {expression_tree_listed} at an expression-tree call")
    for kind in CALL_ROW_KINDS:
        print(f"  {kind}: {dosai.get(kind, collections.Counter()).total()} rows, {matched_by_kind[kind]} match a build call, "
              f"{expression_tree_by_kind[kind]} an expression-tree call, {unmatched_by_kind[kind].total()} neither")
    if calls.total() and compared_dosai_rows:
        print(f"recall {matched_total / calls.total():.3f} ({matched_total}/{calls.total()}), "
              f"precision {matched_total / compared_dosai_rows:.3f} ({matched_total}/{compared_dosai_rows})")
    other_kinds = sorted(kind for kind in dosai if kind not in CALL_ROW_KINDS)
    for kind in other_kinds:
        rows = dosai[kind]
        at_build_call = (rows & calls).total()
        print(f"inferred {kind}: {rows.total()} rows, {at_build_call} name a method the build calls at that site")
    _print_rows("only in the build", remaining_reference)
    _print_rows("expression-tree call dosai does not list", remaining_expression_tree)
    for kind in CALL_ROW_KINDS:
        _print_rows(f"only in dosai, {kind}", unmatched_by_kind[kind])
    return 0


if __name__ == "__main__":
    sys.exit(main())
