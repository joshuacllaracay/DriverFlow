# DriverFlow for Claude Code

This folder contains instructions for creating a new application. It contains no installer or compiled program.

## Start on Windows

1. Extract the ZIP. Open the folder containing CLAUDE.md and the .claude directory. Use this as the project root.
2. In File Explorer, type `powershell` in that folder’s address bar and press Enter. Use a regular Windows account.
3. Check the tools and start Claude Code.

```powershell
dotnet --list-sdks
claude --version
claude
```

Use a [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Claude Code](https://code.claude.com/docs/en/quickstart). For Visual Studio, use a version supporting .NET 10 with the .NET desktop development workload.

## Optional plugins

Enter these commands individually inside Claude Code. Review any plugin prompts. Skip the marketplace step if it is already configured.

```text
/plugin marketplace add dotnet/skills
/plugin install dotnet@dotnet-agent-skills
/plugin install dotnet-test@dotnet-agent-skills
/plugin install dotnet-diag@dotnet-agent-skills
```

Restart Claude Code in this folder and run `/skills`. The [Microsoft .NET collection](https://github.com/dotnet/skills) covers implementation, testing and performance diagnosis. The two DriverFlow skills are already in the extracted project. No repository cloning is necessary.

## Build the app

Run `/build-driverflow` inside Claude Code. Use the same command to resume after a break. Review the permissions Claude requests. A regular build should not need an administrator terminal.

If the command is missing, confirm that .claude/skills was extracted and restart Claude Code in this folder. You can also paste the following directly.

```text
Read CLAUDE.md and .claude/skills/build-driverflow/SKILL.md in this folder. Follow them now to implement DriverFlow, starting with the first unfinished milestone. Build and run isolated tests after each milestone, fix failures and keep going. Do not elevate or modify drivers on my computer. Finish with exact launch instructions and a summary of what still requires a Windows VM.
```

## Review the result

Run `/driver-check` for an additional review after changes. Claude will inspect the project and run safe checks it can verify. Use a disposable Windows VM for real installation testing. The app uses Windows Update for initial coverage. Manufacturer-only releases may be absent.

[Claude Code skills](https://code.claude.com/docs/en/skills) · [Project instructions](https://code.claude.com/docs/en/memory) · [Plugin setup](https://code.claude.com/docs/en/plugins/install)
