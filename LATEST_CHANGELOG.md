## v1.11.8 (patch)

Changes since v1.11.7:

- Move the small-content padding test away from other pending image tests [patch] (Claude)
- Move the unreadable-file tests away from other pending image tests [patch] (Claude)
- Skip an image that cannot be read or written instead of ending the batch [patch] (Claude)
- Pad small images around their content instead of shrinking it [patch] (Claude)
- Claim an image's output name only once it is written [patch] (Claude)
- Keep the heading fixer out of indented code and per-rule [patch] (Claude)
- Read a solution's projects when packages verbs get a .sln or .slnx [patch] (Claude)
- Drop a build-generated file committed by mistake (Claude)
- Honour MD004 consistent and sublist styles in markdown lint [patch] (Claude)
- Resolve and check the dedup path once, in DedupSettings (Claude)
- Write codegen output to stdout verbatim instead of in a panel [patch] (Claude)
- Exit 1 from dedup and markdown verbs when --path is missing or a file [patch] (Claude)
- Cover the not-written and nothing-to-bump paths of packages update (Claude)
- Skip the pull request when sync started on the sync branch [patch] (Claude)
- Write a \<Version\> child element when packages update bumps it [patch] (Claude)

