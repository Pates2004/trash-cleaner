from dataclasses import replace
import math
from pathlib import Path
import time
from uuid import uuid4

import core
import globalPluginHandler
import globalVars
import gui
from gui import guiHelper, nvdaControls, settingsDialogs
from logHandler import log
from scriptHandler import script
import ui
import wx

from .operation import Operation, validate_folder
from .schedule import AGES, ALL_TARGETS, INTERVALS, MODES, NEVER, STARTUP, STATE_FILE, TARGETS, CustomFolder, Schedule, Selection


TITLE = "Trash cleaner"
ADDON_DIR = Path(__file__).resolve().parents[2]
ENGINE = ADDON_DIR / "engine" / "TrashCleaner.Engine.exe"
SCHEDULE_PATH = ADDON_DIR / STATE_FILE


class TrashCleanerSettings(settingsDialogs.SettingsPanel):
    title = TITLE
    plugin = None

    def makeSettings(self, settingsSizer):
        helper = guiHelper.BoxSizerHelper(self, sizer=settingsSizer)
        self.custom = list(self.plugin.schedule.custom)
        self.hidden = set(self.plugin.schedule.hidden)
        self.options = self.catalog()
        self.interval = helper.addLabeledControl(
            "Automatyczne &czyszczenie", wx.Choice, choices=[item.label for item in INTERVALS],
        )
        self.interval.SetSelection(next(
            index for index, item in enumerate(INTERVALS) if item.key == self.plugin.schedule.key
        ))
        self.manual_controls = self.add_target_controls(
            helper, "Miejsca czyszczenia &skrótami", "dla skrótów", self.plugin.schedule.manual,
        )
        self.automatic_controls = self.add_target_controls(
            helper, "Miejsca czyszczenia &automatycznego", "dla automatu", self.plugin.schedule.automatic,
        )
        self.active_list = self.manual_controls[0]
        actions = wx.BoxSizer(wx.HORIZONTAL)
        self.add_action(actions, "&Dodaj folder…", lambda event: self.edit_folder(None))
        self.edit = self.add_action(actions, "&Edytuj folder…", lambda event: self.edit_folder(self.selected_folder()))
        self.remove = self.add_action(actions, "Usuń &pozycję", lambda event: self.remove_selected(self.active_list))
        helper.addItem(actions)
        actions = wx.BoxSizer(wx.HORIZONTAL)
        self.remove_all = self.add_action(actions, "Usuń w&szystkie", lambda event: self.replace_catalog(False))
        self.add_action(actions, "Przywróć &fabryczne", lambda event: self.replace_catalog(True))
        helper.addItem(actions)
        self.update_actions()

    def catalog(self):
        return [(key, label) for key, label in TARGETS if key not in self.hidden] + [
            (folder.id, folder.label) for folder in self.custom
        ]

    def add_action(self, row, label, handler):
        button = wx.Button(self, label=label)
        button.Bind(wx.EVT_BUTTON, handler)
        row.Add(button, flag=wx.RIGHT, border=6)
        return button

    def add_target_controls(self, helper, label, scope, selection):
        target_list = helper.addLabeledControl(
            label, nvdaControls.CustomCheckListBox, choices=[label for _, label in self.options],
            size=self.FromDIP(wx.Size(-1, 105)),
        )
        target_list.CheckedItems = [index for index, (key, _) in enumerate(self.options) if key in selection.targets]
        if self.options:
            target_list.Select(0)
        target_list.Bind(wx.EVT_SET_FOCUS, lambda event: self.on_selection(event, target_list))
        target_list.Bind(wx.EVT_LISTBOX, lambda event: self.on_selection(event, target_list))
        target_list.Bind(wx.EVT_KEY_DOWN, lambda event: self.on_key(event, target_list))
        actions = wx.BoxSizer(wx.HORIZONTAL)
        select_all = wx.Button(self, label=f"Zaznacz wszystkie {scope}")
        clear_all = wx.Button(self, label=f"Odznacz wszystkie {scope}")
        select_all.Bind(wx.EVT_BUTTON, lambda event: self.set_all_targets(target_list, True, scope))
        clear_all.Bind(wx.EVT_BUTTON, lambda event: self.set_all_targets(target_list, False, scope))
        actions.Add(select_all, flag=wx.RIGHT, border=6)
        actions.Add(clear_all)
        helper.addItem(actions)
        age = helper.addLabeledControl(
            f"Minimalny wiek plików w Temp i cache {scope}", wx.Choice, choices=[label for _, label in AGES],
        )
        age.SetSelection(next(index for index, (days, _) in enumerate(AGES) if days == selection.age_days))
        return target_list, age

    @staticmethod
    def set_all_targets(target_list, selected: bool, scope: str):
        target_list.CheckedItems = list(range(target_list.GetCount())) if selected else []
        action = "Zaznaczono" if selected else "Odznaczono"
        ui.message(f"{action} wszystkie miejsca czyszczenia {scope}.")

    def read_selection(self, controls):
        target_list, age = controls
        return Selection(
            tuple(key for index, (key, _) in enumerate(self.options) if target_list.IsChecked(index)),
            AGES[age.GetSelection()][0],
        )

    def on_selection(self, event, target_list):
        self.active_list = target_list
        self.update_actions()
        event.Skip()

    def on_key(self, event, target_list):
        if event.GetKeyCode() == wx.WXK_DELETE and event.GetModifiers() == wx.MOD_NONE:
            self.remove_selected(target_list)
        else:
            event.Skip()

    def selected_folder(self):
        index = self.active_list.GetSelection()
        return (next((folder for folder in self.custom if folder.id == self.options[index][0]), None)
                if 0 <= index < len(self.options) else None)

    def update_actions(self):
        self.edit.Enable(self.selected_folder() is not None)
        self.remove.Enable(self.active_list.GetSelection() != wx.NOT_FOUND)
        self.remove_all.Enable(bool(self.options))

    def refresh_catalog(self, manual, automatic, select_key=None):
        self.options = self.catalog()
        for (target_list, _), checked in (
            (self.manual_controls, manual), (self.automatic_controls, automatic)
        ):
            selection = target_list.GetSelection()
            target_list.Set([label for _, label in self.options])
            target_list.CheckedItems = [index for index, (key, _) in enumerate(self.options) if key in checked]
            if self.options:
                index = next((index for index, (key, _) in enumerate(self.options) if key == select_key),
                             max(0, min(selection, len(self.options) - 1)))
                target_list.SetSelection(index)
        self.active_list.SetFocus()
        self.update_actions()

    def selections(self):
        return (set(self.read_selection(self.manual_controls).targets),
                set(self.read_selection(self.automatic_controls).targets))

    def edit_folder(self, current):
        with CustomFolderDialog(self, current, self.custom) as dialog:
            if dialog.ShowModal() != wx.ID_OK:
                return
            folder = dialog.folder
        manual, automatic = self.selections()
        if current is None:
            self.custom.append(folder)
            manual.add(folder.id)
        else:
            self.custom[self.custom.index(current)] = folder
        self.refresh_catalog(manual, automatic, folder.id)

    def remove_selected(self, target_list):
        index = target_list.GetSelection()
        if not 0 <= index < len(self.options):
            return
        self.active_list = target_list
        key, label = self.options[index]
        manual, automatic = self.selections()
        if key in ALL_TARGETS:
            self.hidden.add(key)
        else:
            self.custom = [folder for folder in self.custom if folder.id != key]
        self.refresh_catalog(manual - {key}, automatic - {key})
        ui.message(f"Usunięto z list czyszczenia. {label}")

    def replace_catalog(self, restore):
        question = ("Przywrócić i zaznaczyć wszystkie fabryczne pozycje na obu listach "
                    "oraz usunąć własne foldery z ustawień?" if restore
                    else "Usunąć wszystkie pozycje z obu list czyszczenia?")
        if wx.MessageBox(question, TITLE, wx.YES_NO | wx.NO_DEFAULT | wx.ICON_QUESTION, self) != wx.YES:
            return
        self.custom.clear()
        self.hidden = set() if restore else set(ALL_TARGETS)
        checked = set(ALL_TARGETS) if restore else set()
        self.refresh_catalog(checked, checked)
        ui.message("Przywrócono pozycje fabryczne." if restore else "Usunięto wszystkie pozycje z list.")

    def onSave(self):
        plugin = self.plugin
        if plugin is None:
            return
        try:
            plugin.save_settings(
                INTERVALS[self.interval.GetSelection()].key,
                self.read_selection(self.manual_controls), self.read_selection(self.automatic_controls),
                tuple(self.custom), tuple(key for key in ALL_TARGETS if key in self.hidden),
            )
        except OSError:
            log.exception("Trash cleaner could not save the schedule")
            wx.MessageBox("Nie udało się zapisać harmonogramu Trash cleaner.", TITLE, wx.OK | wx.ICON_ERROR, self)


class CustomFolderDialog(wx.Dialog):
    def __init__(self, parent, current, existing):
        super().__init__(parent, title="Dodaj własny folder" if current is None else "Edytuj własny folder")
        self.current = current
        self.existing = existing
        self.folder = None
        sizer = wx.BoxSizer(wx.VERTICAL)
        helper = guiHelper.BoxSizerHelper(self, orientation=wx.VERTICAL)
        self.path = helper.addLabeledControl("Ś&cieżka folderu", wx.TextCtrl, value=current.path if current else "",
                                             size=self.FromDIP(wx.Size(420, -1)))
        browse = wx.Button(self, label="&Przeglądaj…")
        browse.Bind(wx.EVT_BUTTON, self.on_browse)
        helper.addItem(browse)
        self.mode = helper.addLabeledControl("&Tryb czyszczenia", wx.Choice, choices=[label for _, label in MODES])
        self.mode.SetSelection(0 if current and current.mode == "all" else 1)
        buttons = self.CreateStdDialogButtonSizer(wx.OK | wx.CANCEL)
        save = self.FindWindowById(wx.ID_OK)
        save.SetLabel("&Zapisz folder")
        save.Bind(wx.EVT_BUTTON, self.on_save)
        self.FindWindowById(wx.ID_CANCEL).SetLabel("&Anuluj")
        helper.addItem(buttons)
        sizer.Add(helper.sizer, proportion=1, flag=wx.ALL | wx.EXPAND, border=10)
        self.SetSizerAndFit(sizer)
        self.CentreOnParent()
        self.path.SetFocus()

    def on_browse(self, event):
        with wx.DirDialog(self, "Wybierz folder", defaultPath=self.path.GetValue(),
                          style=wx.DD_DEFAULT_STYLE | wx.DD_DIR_MUST_EXIST) as picker:
            if picker.ShowModal() == wx.ID_OK:
                self.path.SetValue(picker.GetPath())
        self.path.SetFocus()

    def on_save(self, event):
        folder = CustomFolder(self.current.id if self.current else f"custom:{uuid4().hex}",
                              self.path.GetValue().strip(), MODES[self.mode.GetSelection()][0])
        try:
            canonical = validate_folder(ENGINE, folder)
            if any(other.id != folder.id and other.path.casefold() == canonical.casefold() for other in self.existing):
                raise ValueError("Ten folder już jest na liście.")
        except ValueError as error:
            message = str(error)
        except (OSError, TimeoutError, KeyError):
            message = "Nie udało się sprawdzić folderu."
        else:
            self.folder = replace(folder, path=canonical)
            self.EndModal(wx.ID_OK)
            return
        wx.MessageBox(message, TITLE, wx.OK | wx.ICON_ERROR, self)
        self.path.SetFocus()


class ReportDialog(wx.Dialog):
    def __init__(self, parent, summary: str, text: str, can_clean: bool):
        super().__init__(parent, title="Trash cleaner — raport", style=wx.DEFAULT_DIALOG_STYLE | wx.RESIZE_BORDER)
        sizer = wx.BoxSizer(wx.VERTICAL)
        self.summary = wx.StaticText(self, label=summary)
        self.summary.Wrap(self.FromDIP(480))
        sizer.Add(self.summary, flag=wx.EXPAND | wx.ALL, border=10)
        label = wx.StaticText(self, label="Szczegóły &raportu")
        self.report = wx.TextCtrl(self, value=text, style=wx.TE_MULTILINE | wx.TE_READONLY, name="Raport")
        sizer.Add(label, flag=wx.TOP | wx.LEFT | wx.RIGHT, border=10)
        sizer.Add(self.report, proportion=1, flag=wx.EXPAND | wx.ALL, border=10)

        buttons = wx.StdDialogButtonSizer()
        if can_clean:
            accept = wx.Button(self, wx.ID_YES, "&Usuń trwale")
            decline = wx.Button(self, wx.ID_NO, "&Nie usuwaj")
            buttons.AddButton(accept)
            buttons.AddButton(decline)
            self.SetAffirmativeId(wx.ID_YES)
            self.SetEscapeId(wx.ID_NO)
            accept.Bind(wx.EVT_BUTTON, lambda event: self.EndModal(wx.ID_YES))
        else:
            decline = wx.Button(self, wx.ID_CANCEL, "&Zamknij")
            buttons.AddButton(decline)
            self.SetEscapeId(wx.ID_CANCEL)

        decline.Bind(wx.EVT_BUTTON, lambda event: self.EndModal(decline.GetId()))
        self.decline = decline
        self.decline.SetDefault()
        buttons.Realize()
        sizer.Add(buttons, flag=wx.EXPAND | wx.LEFT | wx.RIGHT | wx.BOTTOM, border=10)
        self.SetSizer(sizer)
        self.SetMinSize(self.FromDIP(wx.Size(525, 305)))
        self.SetSize(self.FromDIP(wx.Size(720, 440)))
        self.CenterOnScreen()

    def show(self) -> int:
        self.report.SetInsertionPoint(0)
        self.decline.SetFocus()
        return self.ShowModal()


class GlobalPlugin(globalPluginHandler.GlobalPlugin):
    def __init__(self):
        super().__init__()
        self._active = not (globalVars.appArgs.secure or globalVars.appArgs.launcher)
        self._startup_pending = False
        self._timer = None
        self._operation = None
        self._dialog = None
        self._error_reported = False
        self.schedule = Schedule(NEVER, manual=Selection(()), automatic=Selection(()))
        if not self._active:
            return

        try:
            self.schedule = Schedule.read(SCHEDULE_PATH)
        except (OSError, ValueError):
            log.exception("Trash cleaner could not read the schedule")
            wx.CallAfter(self._report_schedule_error)

        TrashCleanerSettings.plugin = self
        settingsDialogs.NVDASettingsDialog.categoryClasses.append(TrashCleanerSettings)
        core.postNvdaStartup.register(self._on_startup)
        wx.CallAfter(self._arm)

    def terminate(self):
        if self._active:
            self._active = False
            core.postNvdaStartup.unregister(self._on_startup)
            settingsDialogs.NVDASettingsDialog.categoryClasses.remove(TrashCleanerSettings)
            TrashCleanerSettings.plugin = None
            self._stop_timer()
            if self._operation is not None:
                self._operation.stop()
            if self._dialog and self._dialog.IsModal():
                self._dialog.EndModal(wx.ID_CANCEL)
        super().terminate()

    def save_settings(self, key: str, manual: Selection, automatic: Selection,
                      custom: tuple[CustomFolder, ...] = (), hidden: tuple[str, ...] = ()) -> None:
        interval_changed = key != self.schedule.key
        if interval_changed:
            schedule = Schedule.starting_at(key, time.time(), manual, automatic, custom, hidden)
        else:
            schedule = replace(self.schedule, manual=manual, automatic=automatic, custom=custom, hidden=hidden)
        if schedule == self.schedule:
            try:
                if Schedule.read(SCHEDULE_PATH) == schedule:
                    return
            except (OSError, ValueError):
                pass
        schedule.write(SCHEDULE_PATH)
        self.schedule = schedule
        if interval_changed or not automatic.targets:
            self._startup_pending = False
        self._arm()

    def _report_schedule_error(self) -> None:
        if self._active:
            ui.message("Nie udało się odczytać harmonogramu Trash cleaner. Automatyczne czyszczenie jest wyłączone.")

    def _on_startup(self) -> None:
        self._startup_pending = self.schedule.key == STARTUP and bool(self.schedule.automatic.targets)
        self._arm()

    def _stop_timer(self) -> None:
        if self._timer is not None:
            self._timer.Stop()
            self._timer = None

    def _arm(self) -> None:
        self._stop_timer()
        if not self._active or self._operation is not None or not self.schedule.automatic.targets:
            return
        if self._startup_pending:
            delay = 1
        elif self.schedule.due is not None:
            seconds = min(self.schedule.due - time.time(), 60)
            delay = max(1, math.ceil(seconds * 1000))
        else:
            return
        self._timer = wx.CallLater(delay, self._on_timer)

    def _on_timer(self) -> None:
        self._timer = None
        if not self._active or self._operation is not None or not self.schedule.automatic.targets:
            return
        now = time.time()
        if self._startup_pending:
            self._startup_pending = False
        elif self.schedule.due is not None and self.schedule.due <= now:
            next_schedule = Schedule.starting_at(
                self.schedule.key, now, self.schedule.manual, self.schedule.automatic,
                self.schedule.custom, self.schedule.hidden,
            )
            try:
                next_schedule.write(SCHEDULE_PATH)
            except OSError:
                log.exception("Trash cleaner could not save the next automatic cleanup time")
                ui.message("Trash cleaner wstrzymał automat. Zapis terminu czyszczenia się nie powiódł.")
                return
            self.schedule = next_schedule
        else:
            self._arm()
            return
        self._start("automatic")

    @script(
        description="Pokazuje raport Trash cleaner i pyta o potwierdzenie czyszczenia.",
        category=TITLE,
        gesture="kb:NVDA+delete",
    )
    def script_showTrashReport(self, gesture):
        self._start("preview")

    @script(
        description="Czyści Trash bez pytania i odczytuje wyniki.",
        category=TITLE,
        gesture="kb:NVDA+shift+delete",
    )
    def script_cleanTrashNow(self, gesture):
        self._start("quick")

    def _start(self, mode: str) -> None:
        if not self._active:
            return
        if self._operation is not None:
            if mode != "automatic":
                ui.message("Trash cleaner jest w trakcie pracy.")
            return
        self._stop_timer()
        selection = self.schedule.automatic if mode == "automatic" else self.schedule.manual
        operation = Operation(
            mode, ENGINE, selection,
            lambda *args: wx.CallAfter(self._show_preview, *args),
            lambda *args: wx.CallAfter(self._on_finished, *args),
            custom=self.schedule.custom,
        )
        self._operation = operation
        operation.start()

    def _show_preview(self, operation: Operation, data: dict) -> None:
        accepted = False
        frame = gui.mainFrame
        try:
            if not self._active or self._operation is not operation:
                return
            frame.prePopup()
            try:
                self._dialog = ReportDialog(frame, data["Summary"], data["Text"], data["CanClean"])
                with self._dialog as dialog:
                    accepted = dialog.show() == wx.ID_YES and data["CanClean"]
            finally:
                frame.postPopup()
        except Exception:
            log.exception("Trash cleaner could not open its report dialog")
            if self._active:
                ui.message("Nie udało się otworzyć raportu Trash cleaner.")
        finally:
            self._dialog = None
            operation.answer(accepted and self._active)

    def _on_finished(self, operation: Operation, result: dict | None, error: Exception | None) -> None:
        if not self._active or self._operation is not operation:
            return
        self._operation = None
        if error is not None:
            log.error("Trash cleaner engine failed: %s", error)
            if operation.mode != "automatic" or not self._error_reported:
                ui.message("Błąd Trash cleaner. Szczegóły są w dzienniku NVDA.")
            self._error_reported = True
        elif result is not None:
            self._error_reported = False
            if operation.mode in ("automatic", "quick"):
                ui.message(result["Summary"])
                if result["Issues"]:
                    log.warning("Trash cleaner %s cleanup: %s", operation.mode, result["Text"])
            else:
                ui.message(" ".join(line for line in result["Speech"].splitlines() if line))
        self._arm()
