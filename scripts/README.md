# Dosai scripts

## `dataflow_perf_harness.py`

Runs a focused performance and precision harness for `dataflows`.

The harness:

- builds Dosai, unless `--skip-build` is supplied;
- generates small C# fixtures for CLI-to-command, interprocedural command, sanitized command, and file-read flows;
- checks every graph edge references existing nodes;
- checks expected sink categories are present or absent;
- analyzes `Dosai/DataFlow.cs` as a self-analysis regression case;
- optionally analyzes the full `Dosai` source tree with `--include-dosai`.

Examples:

```bash
python3 scripts/dataflow_perf_harness.py --skip-build
```

```bash
python3 scripts/dataflow_perf_harness.py --skip-build --include-dosai --timeout 120
```

Use `--keep` to preserve generated fixtures and JSON outputs for diffing.

## `build-reference/`

Compares the call rows of `dosai methods` for one project with a compilation of what MSBuild gives that project's compiler.

`run.sh` builds the project and asks MSBuild for its Compile items, resolved references and analyzers. `list-calls.cs` compiles them with the Roslyn version Dosai uses and lists each invocation, object creation and property accessor with its position, its target and the assembly it binds to. `compare.py` matches those calls with the `MethodCalls` rows by file, line, column and target. It also checks that a matched call into a referenced assembly binds to the same one as in the build and, for a call into a package, that its purl names that package and version. `list-il-calls.cs` and `check-il.py` then look for each row among the IL calls of its statement in the built assembly, which finds rows that have no call behind them.

From the repository root:

```bash
scripts/build-reference/run.sh path/to/App/App.csproj path/to/scan-root /tmp/build-reference dotnet run --project Dosai/Dosai.csproj --
```

Set `TARGET_FRAMEWORK` for a project with several target frameworks.
