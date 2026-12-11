import json
from pathlib import Path
import subprocess
from threading import Event, Lock, Thread
from typing import Callable

from .schedule import CustomFolder, Selection


def validate_folder(executable: Path, folder: CustomFolder) -> str:
    try:
        result = subprocess.run(
            [str(executable), "--validate-folder"], input=json.dumps(folder.to_json()) + "\n",
            capture_output=True, text=True, encoding="utf-8", creationflags=subprocess.CREATE_NO_WINDOW,
            timeout=5,
        )
    except subprocess.TimeoutExpired as error:
        raise ValueError("Upłynął czas sprawdzania folderu.") from error
    if result.returncode:
        raise ValueError(result.stderr.strip() or "Nie udało się sprawdzić folderu.")
    return json.loads(result.stdout)["Path"]


class Operation:
    def __init__(
        self,
        mode: str,
        executable: Path,
        selection: Selection,
        preview: Callable,
        finished: Callable,
        custom: tuple[CustomFolder, ...] = (),
    ):
        self.mode = mode
        self._executable = executable
        self._selection = selection
        self._preview = preview
        self._finished = finished
        self._custom = tuple(folder for folder in custom if folder.id in selection.targets)
        self._lock = Lock()
        self._process = None
        self._decision = Event()
        self._accepted = False
        self._cancelled = False

    def start(self) -> None:
        Thread(target=self._run, name="TrashCleaner", daemon=True).start()

    def answer(self, accepted: bool) -> None:
        self._accepted = accepted
        self._decision.set()

    def stop(self) -> None:
        with self._lock:
            self._cancelled = True
            self._decision.set()
            if self._process is not None:
                try:
                    self._process.kill()
                except OSError:
                    pass

    def _run(self) -> None:
        result = None
        error = None
        try:
            with self._lock:
                if self._cancelled:
                    return
                args = ["--request"] if self._custom else [
                    "--targets", ",".join(self._selection.targets), "--min-age", str(self._selection.age_days)
                ]
                self._process = subprocess.Popen(
                    [str(self._executable), *args],
                    stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                    stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace",
                    creationflags=subprocess.CREATE_NO_WINDOW,
                )
                process = self._process
            with process:
                try:
                    if self._custom:
                        process.stdin.write(json.dumps({
                            "targets": self._selection.targets,
                            "minimumAgeDays": self._selection.age_days,
                            "customFolders": [folder.to_json() for folder in self._custom],
                        }) + "\n")
                        process.stdin.flush()
                    report = self._read(process, "preview")
                    if self.mode == "preview":
                        self._preview(self, report)
                        self._decision.wait()
                    accepted = not self._cancelled and (self.mode != "preview" or self._accepted)
                    if accepted:
                        process.stdin.write("clean\n")
                    process.stdin.close()
                    if accepted:
                        result = self._read(process, "result")
                    if process.wait():
                        raise RuntimeError(f"Engine exit code {process.returncode}")
                finally:
                    if process.poll() is None:
                        process.kill()
        except Exception as failure:
            error = failure
        finally:
            with self._lock:
                self._process = None
                cancelled = self._cancelled
            if not cancelled:
                self._finished(self, result, error)

    @staticmethod
    def _read(process: subprocess.Popen, phase: str) -> dict:
        line = process.stdout.readline()
        try:
            message = json.loads(line)
        except ValueError as error:
            details = line.strip() or f"Engine exit code {process.poll()}"
            raise RuntimeError(details) from error
        if not isinstance(message, dict) or message.get("Phase") != phase:
            raise RuntimeError(f"Unexpected engine phase ({phase})")
        if (not isinstance(message.get("Text"), str) or not isinstance(message.get("Summary"), str)
                or type(message.get("Issues")) is not int):
            raise RuntimeError("Invalid engine message")
        if phase == "preview" and type(message.get("CanClean")) is not bool:
            raise RuntimeError("Invalid engine preview")
        if phase == "result" and not isinstance(message.get("Speech"), str):
            raise RuntimeError("Invalid engine speech")
        return message
