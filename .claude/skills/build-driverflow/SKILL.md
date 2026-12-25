---
name: build-driverflow
description: Build or resume DriverFlow from the project brief and verify each milestone.
disable-model-invocation: true
---

Read CLAUDE.md in the project root and DEVELOPMENT_STATUS.md if present. Implement DriverFlow now, starting at the first unfinished requirement. Work inside this project. Do not change drivers, elevate, run installers, modify system policy, or perform live update operations on the development PC.

1. Inspect project files, git status, OS and `dotnet --info`. Summarize the next milestone in one sentence and proceed immediately. Preserve existing files and use local .NET plugins when helpful.
2. Get the smallest usable scan-to-results flow compiling first. Separate the offline inventory path from online WUA search. Next implement the shared selection planner and its tests before connecting any privileged code. Follow the remaining milestones in CLAUDE.md.
3. Keep changes focused. Compile affected projects early and run relevant isolated tests after each milestone. Fix build or test failures and rerun. Do not install global tools or change machine configuration to fix a project issue. If blocked on Windows-only tooling, finish independent code, tests and documentation.
4. Validate the final solution in Release mode and run the safe checks from .claude/skills/driver-check/SKILL.md. Record evidence in DEVELOPMENT_STATUS.md. Avoid stopping at scaffolding or a visual mockup.
5. Report what works, exact commands to run the app from PowerShell, Visual Studio startup project, test counts, measured performance if available, output paths and remaining Windows VM checks. Clearly distinguish unexecuted checks.
