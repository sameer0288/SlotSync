# CLAUDE.md

## Git
- Never add `Co-Authored-By: Claude ...` or any other Claude/AI attribution line to commit messages.
- Never add "Generated with Claude Code" (or similar) to pull request descriptions.
- Commit author for this repo is `sameer0288 <sameersheikh0288@gmail.com>` (set in the repo's local git config). Commit signing is disabled for this repo only.
- Do not deploy anything unless explicitly asked.

## Project
- Backend: `backend/` (.NET 10, run with `dotnet run --project src/SlotSync.API --launch-profile http`, test with `dotnet test`).
- Frontend: `frontend/` (`npm run dev`, `npm run build`).
- Local SQL Server runs in the Podman container `slotsync-sql` on `[::1],14333`.
