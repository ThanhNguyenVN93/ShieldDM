---
name: git-flow
description: >-
  Full Git Flow workflow for initializing repositories, managing main/develop/feature/release/hotfix
  branches, enforcing Conventional Commits, bumping semantic versions, running tests, and
  publishing tagged GitHub Releases safely.
---

# Full Git Flow Workflow

Use this skill whenever the user asks to initialize Git, follow Git Flow, create feature/release/hotfix branches, bump versions, tag releases, or publish to GitHub.

---

## 1. Branch Model

| Branch | Purpose | Branched From | Merges Back Into |
| :--- | :--- | :--- | :--- |
| `main` | Production-ready code & release tags (`vX.Y.Z`) | — | — |
| `develop` | Integration branch for next release | `main` | — |
| `feature/<name>` | New features or non-urgent improvements | `develop` | `develop` |
| `release/vX.Y.Z` | Version bump, final QA, installer/package build | `develop` | `main` (tagged) + `develop` |
| `hotfix/vX.Y.Z` | Urgent production bug fixes | `main` | `main` (tagged) + `develop` |

---

## 2. Repository Initialization (First-Time Setup)

1. Check if `.git` exists (`git status`). If not:
   - Create `.gitignore` appropriate for the stack (exclude `bin/`, `obj/`, `dist/`, `node_modules/`, `.vs/`, `.shielddm/`, `*.pdb`, `*.pfx`, `.env`, secrets).
   - Run `git init -b main`.
   - Stage and make the initial commit:
     ```powershell
     git add .
     git commit -m "chore: initial project setup"
     ```
2. Create `develop` from `main`:
   ```powershell
   git checkout -b develop
   ```
3. When connecting a remote (`origin`):
   ```powershell
   git remote add origin <repo-url>
   git push -u origin main
   git push -u origin develop
   ```

---

## 3. Feature Flow (`feature/<name>`)

1. Start from latest `develop`:
   ```powershell
   git checkout develop
   git pull origin develop  # if remote exists
   git checkout -b feature/<name>
   ```
2. Work in small, atomic commits using **Conventional Commits**:
   - `feat: ...` (new feature)
   - `fix: ...` (bug fix)
   - `refactor: ...` (code restructuring)
   - `test: ...` (adding/updating tests)
   - `docs: ...` (documentation)
   - `chore: ...` (build, tooling, dependencies)
3. Run tests before finishing, then merge back into `develop` (or open a PR):
   ```powershell
   git checkout develop
   git merge --no-ff feature/<name> -m "feat: merge feature/<name>"
   git branch -d feature/<name>
   ```

---

## 4. Release Flow (`release/vX.Y.Z`)

1. Branch from `develop`:
   ```powershell
   git checkout develop
   git checkout -b release/vX.Y.Z
   ```
2. Bump version numbers consistently across project files (e.g. `.csproj`, `.iss`, `publish-release.ps1`, `package.json`), then run **all tests** and **Release build/packaging**.
3. Commit version bump & release prep:
   ```powershell
   git add -A
   git commit -m "chore(release): prepare vX.Y.Z"
   ```
4. Merge into `main`, tag, and merge back into `develop`:
   ```powershell
   git checkout main
   git merge --no-ff release/vX.Y.Z -m "chore(release): vX.Y.Z"
   git tag -a vX.Y.Z -m "Release vX.Y.Z"

   git checkout develop
   git merge --no-ff release/vX.Y.Z -m "chore: sync release vX.Y.Z back to develop"
   git branch -d release/vX.Y.Z
   ```
5. Push branches, tags, and publish artifacts (e.g. Portable ZIP, Installer `.exe`, `CHECKSUMS.sha256.txt`):
   ```powershell
   git push origin main develop --tags
   # If GitHub CLI (gh) is available:
   # gh release create vX.Y.Z <artifacts...> --title "vX.Y.Z" --generate-notes
   ```

---

## 5. Hotfix Flow (`hotfix/vX.Y.Z`)

1. Branch directly from `main`:
   ```powershell
   git checkout main
   git checkout -b hotfix/vX.Y.Z
   ```
2. Fix the bug, bump patch version (`X.0.(Z+1)`), run full tests, and commit (`fix: ...`).
3. Merge into `main` (with tag) and `develop`:
   ```powershell
   git checkout main
   git merge --no-ff hotfix/vX.Y.Z -m "fix(hotfix): vX.Y.Z"
   git tag -a vX.Y.Z -m "Hotfix vX.Y.Z"

   git checkout develop
   git merge --no-ff hotfix/vX.Y.Z -m "chore: sync hotfix vX.Y.Z to develop"
   git branch -d hotfix/vX.Y.Z
   ```

---

## 6. Safety Guardrails

- **Never** force-push (`git push --force`) to `main` or `develop`.
- **Never** commit secrets, API keys, `.pfx` certificates, or large build outputs (`bin/`, `obj/`, `dist/`).
- **Always** run the project test suite before merging `feature`, `release`, or `hotfix` branches.
- On Windows PowerShell 5.1, run commands separated by `;` and check `$LASTEXITCODE` instead of `&&`.
