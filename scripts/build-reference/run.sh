#!/usr/bin/env bash
# Usage: run.sh <project file> <scan root> <output directory> <dosai command...>
# Set TARGET_FRAMEWORK for a project with several target frameworks.
set -euo pipefail
shopt -s inherit_errexit

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
readonly here
readonly project=$1
readonly scan_root=$2
readonly out=$3
shift 3

framework_args=()
if [[ -n ${TARGET_FRAMEWORK:-} ]]; then
    framework_args=("-p:TargetFramework=$TARGET_FRAMEWORK")
fi

mkdir -p "$out"
dotnet msbuild "$project" -restore -t:Build "${framework_args[@]}" \
    -getItem:ReferencePathWithRefAssemblies -getItem:Compile -getItem:Analyzer \
    -getProperty:DefineConstants -getProperty:LangVersion -getProperty:Nullable -getProperty:OutputType \
    -getProperty:TargetPath \
    > "$out/msbuild.json"
project_dir=$(cd "$(dirname "$project")" && pwd)
dotnet run "$here/list-calls.cs" -- "$project_dir" "$out/msbuild.json" > "$out/calls.tsv"
"$@" methods --path "$scan_root" --o "$out/dosai.json" > "$out/dosai.log" 2>&1
relative_dir=$(realpath --relative-to="$scan_root" "$project_dir")
python3 "$here/compare.py" "$out/calls.tsv" "$out/dosai.json" "$relative_dir" | tee "$out/compare.txt"
target=$(python3 -c 'import json, sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["Properties"]["TargetPath"])' "$out/msbuild.json")
dotnet run "$here/list-il-calls.cs" -- "$target" "${target%.dll}.pdb" "$project_dir" > "$out/il-calls.tsv"
python3 "$here/check-il.py" "$out/il-calls.tsv" "$out/dosai.json" "$relative_dir" | tee "$out/check-il.txt"
