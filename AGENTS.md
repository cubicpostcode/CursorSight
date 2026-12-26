# Instructions for coding agents

Start with [HANDOVER.md](HANDOVER.md), then [PROJECT_STATUS.md](PROJECT_STATUS.md). Structure and decisions: [ARCHITECTURE.md](ARCHITECTURE.md).

- The users are blind or have low vision. Every control needs a name, every action a key, and focus must never be lost.
- Say what a system cannot do. Never fail silently, and never claim support without a test or a person who tried it.
- Never read, capture or announce password fields. No telemetry. No network except Ollama on this computer and, after the user's OK, the download of Ollama itself.
- Core stays free of operating system code. New system features go behind an interface and into the capability report.
- New dependencies need a GPL-3.0-compatible licence, a line in `THIRD-PARTY.md`, and a good reason.
- Warnings are errors. New source files start with the GPL header used in the others.
- Do not change `legacy/`, except to keep 1.0 building.
- At most one new setting for a feature. Voice commands must be learnable by ear.
- Commit small steps to the development branch, and update PROJECT_STATUS.md and HANDOVER.md with them.
