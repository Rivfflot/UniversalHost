# Shortcuts

[简体中文](快捷键.md) · English

Find the window you are using below. Click inside the window or table before using its local shortcuts.

## Global shortcuts

Use these in the main window whenever the corresponding action is available. You can leave menus closed.

| Action | Shortcut |
| --- | --- |
| Save the project | `Ctrl+S` |
| Reload symbols | `Ctrl+R` |
| Open or switch to Settings | `Ctrl+,` |
| Open the log viewer | `Ctrl+L` |
| Download calibration values to the device | `Ctrl+D` |
| Upload calibration values from the device | `Ctrl+F` |
| Toggle auto-fit for all curve monitors | `Ctrl+E` |

`Ctrl+E` turns auto-fit off if it is on in every curve monitor. Otherwise, it turns auto-fit on in all of them.

Right-click an empty area of the current workspace tab to open the window menu.

## Variable lists in Settings

Select variables in the relevant table. Hold `Ctrl` while clicking to select individual rows or `Shift` to select a range.

| List | Action | Shortcut |
| --- | --- | --- |
| Symbols in Monitoring settings or Calibration settings | Add selected variables to the corresponding list and keep the selection | `Enter` |
| Monitored variables | Toggle Monitor for selected variables | `Space` |
| Monitored variables or Calibration variables | Remove selected variables from Settings | `Delete` |

If all selected variables have Monitor checked, Space clears them all. Otherwise it checks them all. When editing text, Space and Delete edit the text.

## Curve monitor

### Variables and measurements

Click the curve monitor before using these shortcuts.

| Action | Shortcut |
| --- | --- |
| Select variable 1–9 | Main keyboard `1`–`9` |
| Remove the selected variable | `Delete` |
| Show or hide the selected curve | `Space` |
| Toggle continuous auto-fit | `E` |
| Toggle pointer coordinates | `X` |
| Toggle nearest point on the selected curve | `C` |
| Toggle vertical cursors | `V` |
| Toggle horizontal cursors | `B` |

Number keys follow the current list order. The numeric keypad is excluded. A number beyond the end of the list leaves the selection unchanged.

### Plot keyboard controls

Move the pointer over the plot first.

Arrow keys are `←`, `↑`, `→` and `↓`.

| Action | Shortcut |
| --- | --- |
| Pan in the chosen direction | Arrow key |
| Change the pan step | `Shift` + arrow key |
| Change the pan step | `Alt` + arrow key |
| Zoom | `Ctrl` + arrow key |
| Fit both axes once | `A` |

- `E` toggles continuous auto-fit in the current window. The Y axis follows the data. Enabling it also restores the full history on the X axis of each visible channel.
- `A` or a middle-click fits both axes once. Each channel shows its full history and the Y axis fits the current data. The continuous auto-fit setting stays unchanged.
- With continuous auto-fit on, incoming data adjusts the Y axis. Right-click and select Fit axes to restore the full X range of all channels again.

### Plot mouse controls

Use these over the plot. For a `Y` combination, first select a variable in this window and hold `Y` throughout the action.

| Action | Mouse control |
| --- | --- |
| Pan the selected variable’s Y axis | `Y` + left drag |
| Zoom the selected variable’s Y axis | `Y` + wheel |
| Pan the plot | Left drag |
| Zoom the plot | Right drag |
| Zoom around the pointer | Wheel |
| Fit both axes once | Middle-click |
| Zoom to a rectangle | Middle drag |
| Zoom to a rectangle | `Alt` + left drag |
| Open the context menu | Right-click |
| Run the plot performance test | Double left-click |
| Pan the X axis | `Ctrl` + left drag |
| Zoom the X axis | `Ctrl` + wheel or right drag |
| Pan the Y axis | `Shift` + left drag |
| Zoom the Y axis | `Shift` + wheel or right drag |

Selecting a variable shows sample positions for its channel on the X axis. For vertical cursors, select a curve on the desired channel before dragging a cursor. ΔX appears when both cursors use the same channel.

## Calibration table

Select a variable in the table first.

| Action | Shortcut |
| --- | --- |
| Remove the selected variable | `Delete` |
| Upload the selected value from the device | `U` |
| Download the selected value to the device | `D` or `Enter` |

When editing Value, `D` and `Delete` edit the text. `Enter` validates the input and writes the selected value to the device. `Esc` cancels the edit.

## Table monitor

| Action | Shortcut |
| --- | --- |
| Remove the selected variable | `Delete` |

## Commands window

| Action | Shortcut |
| --- | --- |
| Remove the selected command | `Delete` |
