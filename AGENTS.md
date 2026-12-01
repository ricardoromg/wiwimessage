# Agent Guidelines

## Git Commits
- Make a small, atomic commit for each distinct idea, component, or change (one thing per commit — never bundle unrelated changes together).
- Always ask the user for confirmation before creating any commit, showing the planned commit message(s) and files to be staged.
- Do not use Conventional Commits style (no `feat:`, `fix:`, `chore:`, etc.). Write commit messages as clear, simple English sentences.
- When committing work for a GitHub issue, include its issue number: use `(#N)` for intermediate commits that contribute to an issue, and `Closes #N` (or `Fixes #N`) on the final commit that completes it so GitHub links and closes the issue automatically when pushed to `main`.
