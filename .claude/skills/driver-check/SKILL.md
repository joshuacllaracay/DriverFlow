---
name: driver-check
description: Review DriverFlow selection, safety, responsiveness and offline test evidence without changing drivers.
disable-model-invocation: true
---

Review the current implementation against CLAUDE.md. Report findings without editing source. Build and test outputs in the working tree are allowed. Never elevate, run the installer, start real downloads, perform an online scan, modify drivers or change machine settings.

1. Read the solution, relevant project and build files, test setup and current diff. Check that no build target or test invokes a privileged or live operation. Run only safe Release builds and isolated offline tests. Use explicit project paths if the solution includes integration tests. If the project has not been generated, say so and recommend /build-driverflow.
2. Trace the production path from each button through confirmation to the exact package identities submitted. Check this example with fake offers in tests or by inspection. A and B are eligible recommended packages, C is optional, D is firmware, E is ignored. With B and C checked and the filter hiding C, clicking Update on A must yield A only. Selected must show B and C in confirmation. Update All defaults to A and B. D and E never enter the queue. Verify duplicate offers, identity changes and conflicts separately.
3. Inspect elevation boundaries, helper location, validated requests, package revalidation, consent, signature enforcement, backup paths, cancellation, partial success and restart handling. Flag anything that could install an unapproved update. Distinguish skipped, failed, pending restart and verified results.
4. Trace startup, inventory and search. Look for blocking UI calls, repeated WMI queries per device, unbounded parallel work, excessive UI notifications, stale callbacks, tiny polling intervals and unbounded caches. Use measured evidence if available. Avoid estimating runtime improvements from code inspection alone.
5. Report the most consequential findings first with file and line references, user impact and a minimal fix. Include actual commands, pass and fail counts, coverage gaps and what still needs a Windows VM. Separate observed behavior from code review conclusions.
