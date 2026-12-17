<h1 align="center">
  <img src="docs/logo.png" alt="Total Git" width="560">
</h1>

<p align="center">
  A visual git client for Windows, built with .NET and Avalonia.<br>
  <a href="https://totalgit.e-path.co.uk"><b>totalgit.e-path.co.uk</b></a> ·
  <a href="https://github.com/paulepath/total-git/releases/latest/download/TotalGitApp-win-Setup.exe">Download for Windows</a> ·
  Made by <a href="https://www.e-path.co.uk">E-Path</a>
</p>

![Commit graph with branches, tags, worktrees, remote branch owners and commit details](docs/screenshots/graph.png)

## Features

**The graph**
- **Commit graph** with coloured lanes, author avatars and resizable columns. When a commit has several
  branches or tags, each gets its own line.
- **Main lines drawn thicker**: whichever branches your branch rules mark as main lines (main, features, bugs…).
- **Fold commit runs**: consecutive commits on one line fold into a single "N commits" row; expand it with a click.
- **Update merges**: merges that only bring a branch up to date with a main line can be hidden, or folded so that
  merging it into many branches is one row. A merge where someone fixed a conflict always shows.
- **Filters**: show one developer's commits, or only the current branch's path back to main.
- **History search**: find loaded commits by message, SHA prefix or author, with previous/next matches. Search
  includes message bodies and says when more history remains to load.
- **Squash** a selection of commits into one, or **rebase** just the selected commits onto another branch.

**Branches**
- **Sidebar** of local and remote branches, tags, stashes and worktrees, with ahead/behind counts and a ✕ on
  branches whose remote branch has been deleted.
- **Branch rules**: icons and grouping by name pattern (`feature/`, `bug/`, `hot-fix/`…), with your own icons
  and colours, and which branches count as main lines.
- **Owners of remote branches**: each remote branch shows the avatar of whoever wrote most of its own commits
  (or its pull request's author).
- **Jira tickets** in branch and worktree names show as a chip that opens the ticket, as on pull requests.
- **Delete branches from the remote**, with a warning when a pull request uses the branch.

**Reviews**
- **Pull requests** (GitHub) in the sidebar, grouped into Needs your review, Yours, Others and Drafts and listed
  by number, with checks, review state and the ticket each one is for.
- **A review window for each pull request**: the files in a tree, one file at a time, a box to tick on each
  (kept in sync with GitHub's Viewed), line comments and submitting your review.
- **What changed since you reviewed**: files you'd ticked show as part-reviewed when they change, with the new
  lines marked, and "Only what changed since my last review" shows just those.
- **Local reviews**, before there's a pull request: review a branch against the branch it came off, or a run of
  selected commits, in the same window.
- Keyboard flow (N/P next file, J/K next change, R mark reviewed and go on), hide tests and generated files to
  review later, and one commit at a time.

**Everyday git**
- **Diffs** inline or side by side, with the whole file when you want it, for commits and uncommitted changes.
- **Ignore whitespace** in working, staged, commit and review diffs; the preference is remembered.
- **File history**: the History button above a diff (or Show file history on a file's right-click menu) lists every
  commit that changed the file, following renames, optionally from every branch. Pick one to see its change, or
  tick two to compare those versions.
- **Blame**: the Blame button above a diff (or Blame on a file's right-click menu) shows the file with who last
  changed each run of lines, when and why, and a bar that's brighter for newer changes. Pick a run to see its
  commit, go to it, or blame the file as it was just before that change to keep digging back.
- **Staging and commit** with changed files in a collapsible folder tree (or a flat list) and a filter, plus
  fetch, pull and push.
- **Amend the last commit**, with its message prefilled and a warning if it has already been pushed. Also works
  without staged changes; unavailable before the first commit or during an operation.
- **Undo discarded changes**, including untracked files and their staging state. Backups live in the worktree's
  git directory for up to seven days (last 20 discards), including checkout discards and hard resets. Undo stops
  if affected paths have newer edits. Only changed files are backed up; a submodule keeps just its recorded commit.
- **Merge and rebase** from the right-click menu, including **interactive rebase** (reorder, reword, squash,
  fix up or drop commits).
- **Built-in 3-pane merge tool** for conflicts, with continue / skip / abort for merges and rebases in progress.
- **Add to .gitignore** from a right-click on a file or folder: edit the rule and see which files it will hide.
- **Stashes** and **tags** (annotated or lightweight, push and delete). **Clean up tags not on the remote**
  lists the local tags the remote doesn't have, to delete the ones you pick.
- **GitHub Actions** runs in the sidebar as they happen, with re-run and cancel.

**Tabs and worktrees**
- **Tabs** for several repositories or worktrees at once, restored when you reopen the app. Give a
  repository's tabs a colour, an icon and a name of their own.
- **A new tab** shows tiles of the repositories you've opened before, with their current branch.
- **Worktrees** under `.worktrees/<name>`, opened in a tab, in VS Code or in Visual Studio. **Clean up
  leftovers** deletes, in one go, the folders left behind when a removal was interrupted by a file in use.
- **Clean up branches deleted on remote** removes a branch's worktree along with the branch.
- **Pull request worktrees** (folders named `pr-<number>-…`) show the number in a pill: green while the pull
  request is open, purple once it's merged.
- **VS Code and Visual Studio extensions** list the worktrees and switch between them (see below).

| Reviewing changes | Recent repositories and coloured tabs |
| --- | --- |
| ![A review window with a file tree, review boxes and a diff](docs/screenshots/local-review.png) | ![Tiles of recently opened repositories, and coloured tabs](docs/screenshots/recent-tiles.png) |

| Side-by-side diff | Staging and commit |
| --- | --- |
| ![Side-by-side diff of a commit](docs/screenshots/side-by-side-diff.png) | ![Staging uncommitted changes with an inline diff](docs/screenshots/staging.png) |

| Resolving a merge conflict | Interactive rebase |
| --- | --- |
| ![The 3-pane merge tool with a merge in progress](docs/screenshots/merge-tool.png) | ![Interactive rebase: pick, squash and reword commits](docs/screenshots/interactive-rebase.png) |

Right-click a changed file or folder to add it to `.gitignore`, with a live list of what the rule hides:

<img src="docs/screenshots/gitignore.png" alt="Add to .gitignore: an editable rule with the files it matches" width="560">

<sub>Screenshots use a made-up demo repository and people.</sub>

## Install

Download **`TotalGitApp-win-Setup.exe`** from the [latest release](https://github.com/paulepath/total-git/releases/latest)
and run it. It installs for the current user (no admin) and adds a Start-menu shortcut.

The build isn't code-signed yet, so on first install Windows SmartScreen may show
"Windows protected your PC". Choose **More info → Run anyway**.

Requires [git](https://git-scm.com/) on `PATH` (used for commits, fetch/pull/push, merge, rebase, stash, tags and worktrees).
Pull requests and Actions need the repository to be on GitHub; everything else works with any remote.

## Updates

Every push to `master` that changes the app is built by GitHub Actions and published as a release (`v0.3.<run>`).
The installed app checks for a new release at start-up and every half hour, downloads it in the
background, and shows an **Update** button. Restart to apply it, or it's applied when you next close the app.

## As git's merge tool

`TotalGit.exe --merge <file>` opens just the merge tool for one conflicted file, and exits when its window closes:

| Exit | Meaning |
|------|---------|
| 0 | Saved with every conflict resolved (or one side's whole version taken) |
| 1 | Closed without saving; the file is untouched |
| 2 | Bad arguments, no such file, or not in a git repository |
| 3 | Not something it can merge: deleted on one side, binary, not UTF-8, or not conflicted (no window opens) |

It never stages the file (git mergetool does that after exit 0), and it doesn't touch your settings or open tabs.
A one-line reason goes to stderr. To make it git's merge tool:

```
git config --global merge.tool totalgit
git config --global mergetool.totalgit.cmd '"C:/Users/<you>/AppData/Local/TotalGitApp/current/TotalGit.exe" --merge "$MERGED"'
git config --global mergetool.totalgit.trustExitCode true
```

Then `git mergetool` opens it for each conflicted file. Use the `current\TotalGit.exe` path, not the
`Total Git.exe` launcher beside it.

## VS Code extension

Each release carries a Total Git extension for VS Code. Install it from the **▾** next to the toolbar's **VS Code**
button. Once it's installed, Total Git keeps it up to date.

- **Worktrees view.** The Total Git icon in VS Code's activity bar lists the repository's worktrees, with each one's
  branch, ahead/behind counts and uncommitted changes. Click one to switch the window to it, or use its button to open
  it in a new window. The status bar shows the current worktree; click it to switch.
- **Open in Total Git** shows the repository or a worktree in the Total Git that's already running. Starting Total
  Git again with a folder (`TotalGit.exe <folder>`) does the same.
- **Resolve Conflict in Total Git** is on conflicted files in Source Control. It opens the merge window and stages
  the file once it's saved.

The source is in `vscode/`. `npm ci` then `npm run package` builds `totalgit.vsix`.

## Visual Studio extension

Each release also carries one for Visual Studio 2022 and 2026. Install it from the **▾** next to the toolbar's
**Visual Studio** button. That opens Visual Studio's own installer, which finishes once Visual Studio is closed.
Later releases update it when Total Git starts while Visual Studio is closed.

- **Worktrees window** (View > Other Windows, or Tools > Total Git > Worktrees). It lists the worktrees with branch,
  ahead/behind and uncommitted changes, and conflicts are marked. Double-click one to switch: Visual Studio opens the
  same solution in that worktree (or asks which one, when it can't tell) and offers to save first. Right-click to open
  it in a new Visual Studio, in Total Git or in VS Code, or to open its folder.
- **Tools > Total Git > Switch Worktree…** lists them from anywhere; bind it to a key in Tools > Options > Keyboard.
- **Resolve Conflict in Total Git** is on a conflicted file's right-click menu in Solution Explorer and on its tab.
- **Tools > Options > Total Git** sets where Total Git is, if not where its installer puts it.

The source is in `visualstudio/`. `dotnet build visualstudio/TotalGit.VisualStudio.csproj` builds the `.vsix`.

## Build from source

```
dotnet build
dotnet test
dotnet run --project src/TotalGit.App -- <path to a repository>
```

## Website

[totalgit.e-path.co.uk](https://totalgit.e-path.co.uk) is the static site in `site/`, hosted on an Azure Static
Web App (Free) with DNS in Cloudflare:

- `infra/` is the Pulumi program for both. The **Infrastructure** workflow previews changes on every push; run it
  by hand with `apply` to make them.
- The **Website** workflow publishes `site/` whenever it changes.
- `python tools/make_site_images.py` rebuilds the site's images from `docs/screenshots` and the app icon.

## About

Total Git is made by Paul Johnson at [E-Path](https://www.e-path.co.uk). Find out more, and download it, at
[totalgit.e-path.co.uk](https://totalgit.e-path.co.uk).
