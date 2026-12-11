from pathlib import Path


def onInstall():
    pending = Path(__file__).resolve().parent
    installed = pending.parent / "trashCleaner"
    if installed == pending:
        return
    try:
        state = (installed / "schedule.json").read_bytes()
    except FileNotFoundError:
        return
    (pending / "schedule.json").write_bytes(state)
