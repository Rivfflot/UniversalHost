# UniversalHost user guide

[简体中文](使用说明.md) · English

**Already have a configured project?** Open it, check the device and connection settings, then select Device > Connect. Once connected, select Monitor > Start monitoring.

**First time using UniversalHost?** Ask the device supplier for the device ID, connection settings and a symbol file (.elf, .axf or .out) that matches the firmware running on the device.

## Change the interface language

Click the globe to the left of the theme icon in the upper-right corner. Choose English, 简体中文 or System default. Open User guide and Shortcuts windows switch immediately. The application remembers your choice. System default uses Simplified Chinese on Chinese systems and English otherwise.

Changing the language preserves number formats and the names of existing workspace windows and tabs. Start page, Settings, Firmware update and Fault recorder have fixed titles that switch automatically.

## Open or create a project

- **Existing project** — Click Open project on the start page and select a .uhprj file, or click a path under Recent projects. Hover over a path to see it in full. The gray × removes the entry and keeps the file.
- **New project** — Click New project and choose where to save it. In the blank workspace, open Settings > Device, click Add firmware and select the symbol file.
- **Older project** — Follow the conversion prompts. If a firmware file is missing, locate the original first. After conversion, a backup appears beside the original project.

## Connect a device

1. Open Settings > Device, select the connection mode and enter the device ID.
2. Open Settings > Connection and enter the settings supplied with the device.
3. Select Device > Connect. When the connection succeeds, check Device > Device info to verify the target.

| Mode | What to check |
| --- | --- |
| UDP | Local and remote IP addresses and XCP ports. For firmware updates, also check the IAP ports. |
| Serial | Port, baud rate, parity, stop bits and duplex mode. Click Refresh after plugging in the adapter to find the port. |

**Half-duplex serial connections support firmware updates only.** Set Direction as required by the adapter. Use UDP or full-duplex serial for monitoring and calibration.

## Monitor data

### Choose variables to record and display

If your windows already show the variables you need, start monitoring. Stop monitoring before changing acquisition settings. You can leave the device connected.

1. Open Monitor > Monitoring settings. Search under Symbols, select one or more variables and press Enter to add them to Monitored variables. You can also click + beside each variable.
2. Under Monitored variables, check Monitor for each variable to record. For an array element, select the variable, change Offset / index under Properties, then verify its name, type and effective address.
3. Use the Monitor menu to create a window or use an existing one.
4. Click + in the window and select the variables to display. For a long list, filter by channel before searching by name.

| What to inspect | Menu item | Tips |
| --- | --- | --- |
| Current values | New table monitor | For integers, select Hexadecimal under Properties. |
| Trends | New curve monitor | Drag with the left button to pan and scroll to zoom. Right-click and choose Fit axes to restore the full range. |
| Individual status bits | New bit monitor | Give each bit an alias to identify it easily. |

To hide a variable in just one window, remove it there. Clearing Monitor stops acquisition for that variable and removes it from all windows. After checking Monitor again, add it back to each window.

### Start, stop and export

**Export any data you want to keep first.** Restarting monitoring or changing a variable’s monitoring checkbox, channel, type or offset clears the history of every channel.

1. Connect the device and select Monitor > Start monitoring.
2. When finished, select Monitor > Stop monitoring.
3. Select Monitor > Save recorded data. Follow the paths in the notification to the CSV files. Each channel with data has a separate file. A name ending in ch5 identifies channel 5.

### Use multiple channels

Skip this section if you only use channel 0. Otherwise, confirm available channel IDs with the device supplier and open Monitor > Monitoring settings.

- **Add a channel** — Under Channels, enter the ID and click Add channel.
- **Assign variables** — New variables use channel 0. Enter an existing ID in the Channel column under Monitored variables and press Enter. When filtering by channel, Select all affects only visible variables.
- **View curves** — Select a curve to show sample positions for its channel on the X axis. See About > Shortcuts for measurement and zoom controls.
- **Change history length** — Changing History length and clicking Apply clears that channel’s history. Export first if needed.
- **Delete a channel** — Channel 0 is permanent. For another channel, click Delete and then Confirm within three seconds. Its variables move to channel 0. Check Monitor again for those you want to record.

## Calibrate parameters

**Upload** reads current values from the device. **Download** writes values to the device. Confirm that it is safe and permitted to change parameters before writing.

### Change one parameter

1. Open Calibrate > Calibration settings. Under Symbols, search for variables, select one or more and press Enter to add them to Calibration variables. Alternatively, click + beside each variable.
2. Select the variable. Under Properties, check type, effective address and Offset / index. Set Min and Max according to the device requirements.
3. Select Calibrate > New calibration window. Click + in the window and choose the variables to work with.
4. After each connection, select Calibrate > Upload parameters first to read the current values.
5. Enter the target in the Value column. For hexadecimal integers, use the `0x` prefix, for example `0xFF`. Check the variable, unit and value. **Enter ends editing and writes valid values immediately.** An out-of-range value stays on screen without changing the device. Press Esc to cancel the edit.
6. Wait for the notification, select the variable and press U to read it back and verify the actual value.

### Step a calibration value

1. Select a variable. Below its description, enter a positive step on the left (default 1) and a factor greater than 1 on the right (default 2). Use whole steps for integers. The project saves these settings automatically for each variable. Parameter backups omit them.
2. Step buttons are disabled while editing Value. Finish editing and check the displayed value. **Clicking −, +, ÷ or × applies the operation to that value and immediately writes the selected variable.** Wait for the result before clicking again. Integer results round to the nearest integer, with ties away from zero. Out-of-range values are rejected. For Boolean values, + sets True and − sets False.
3. A yellow background marks an unconfirmed value. If a write fails, press U to read back the device value before continuing.

### Back up, restore and write in bulk

- **Back up** — Select Calibrate > Upload parameters, then Calibrate > Save parameters. The application saves a .json file in the project folder.
- **Load a backup** — Select Calibrate > Load parameters and open the file. This fills in values on screen without changing the device.
- **Write from one window** — Click the download button at the top of the calibration window to write only variables with nonempty values in that window.
- **Write in bulk** — Calibrate > Download parameters writes **every calibration variable with a nonempty value in the project, including variables outside the current window**. Finish editing and check all values before downloading.

If a download stops partway through, values already written remain on the device. Upload again to check what changed before deciding whether to retry.

## Run user commands

1. Confirm the command code and purpose with the device supplier. Enter its name and description under Settings > Commands.
2. Click the New command window icon on the toolbar, then click + in the window to select commands.
3. Connect the device. Verify the target and command, click Run on the corresponding row and check the notification.

## Retrieve a fault recording

1. Verify that the project symbols match the current firmware and connect the device.
2. Once the device finishes recording, select Device > Fault recorder and click Start.
3. When recording is complete, follow the displayed path to the CSV file whose name begins with fault_.

If you see Recording incomplete, wait for the device to finish and try again.

## Update firmware

Confirm that an update is permitted. Verify the device ID, connection settings and **.bin file for this specific device**. For serial updates, first select Device > Disconnect. Maintain stable power and communication throughout the update.

1. Open Device > Firmware update, click Choose file and select the .bin file.
2. Verify the device and file again, then click Start update.
3. Wait for Update complete and 100% progress. Keep waiting if an intermediate stage reaches 100%.
4. If the firmware changed, update the symbols as described below and verify monitoring and calibration variables before reconnecting.

To stop, click Cancel and wait for confirmation. A cancelled or failed update can leave the device unable to operate normally. Follow the supplier’s recovery instructions.

### Update symbols after a firmware change

Updating symbols removes monitoring and calibration variables missing from the new symbol table. To keep the previous configuration, use File > Save as first.

1. Disconnect the device and open Settings > Device.
2. If the file name and location are unchanged, click Update symbols. Otherwise, right-click the old entry under Firmware symbol files, select Change path and choose the new file.
3. Check the results. Verify or add variables again as prompted, then press Ctrl+S to save.

**If the update fails, the project keeps the previous symbols.** Check the file and path. Confirm a successful symbol update before reconnecting to the device with the new firmware.

## Save, share and switch projects

- **Save the workspace** — Changes in Settings save automatically. After changing the layout or displayed variables, press Ctrl+S. Save recorded data and parameters separately.
- **Find files** — Open About > Current project and click the project path to open the folder containing the project, recorded data, parameters and fault recordings.
- **Share a project** — For the same firmware, the saved .uhprj file is sufficient for monitoring and calibration. Supply symbol and update files separately. Save as does not copy them.
- **Switch projects** — Wait for any update to finish, stop monitoring and disconnect. Select File > New or File > Open. File > Project history also lists recent projects from the start page.
- **Reset the layout** — About > Reset layout clears the layout and display selections. Save a copy first if needed.

## Troubleshooting

| Problem | What to do |
| --- | --- |
| Connection fails or repeatedly times out | Check power and cables. For UDP, verify local and remote addresses, ports and firewall settings. For serial, check the port and settings. |
| Variable missing | Clear the search and select All channels. If the symbol is missing too, verify that the symbol file matches the firmware. |
| Frame too large when monitoring starts | Filter Monitored variables by the channel in the message, deselect some variables and retry. |
| No data in a monitor | Verify the connection and start monitoring. Check Monitor for the variable, then click + in the window to verify the display selection. |
| Y axis resets after zooming | Click the plot window, press E to disable continuous auto-fit and zoom again. |

Open File > Log viewer and find entries around the time of the problem. To save future logs, turn on Enable logging and Save to file under Settings > Logging. When reporting an issue, include the software version, connection mode, steps, error message and relevant logs.

## Use a local MCP client

Set up access only if you need another client to operate UniversalHost. The client shares the current project and device connection and can switch projects directly. Save your workspace first.

1. Run UniversalHost and a client supporting local stdio on the same computer under the same user account. On Windows, use the same privilege level.
2. Open a project and check Enable MCP access under Settings > MCP. Click Copy setup guide and follow the instructions. If the client accepts JSON directly, use Copy JSON only.
3. Start the service in the client. If several desktop instances are open, choose the target by project path.
4. Hover over the chain icon on the main toolbar to check the connection. Click it to disable access and disconnect clients. Click again to re-enable access.

### Set device permissions

New projects have all four permissions disabled. Enable only the ones needed under Settings > MCP. Permissions are saved with the project and retained by Save as. Check them again after switching projects.

| Permission | What the client can do |
| --- | --- |
| IAP · Allow firmware updates | Start an update using the selected file or another file. |
| Calibration · Allow downloads | Write values within valid configured limits. |
| Calibration · Allow limit changes | Change the allowed range for a parameter. |
| Commands · Allow running configured commands | Run commands that have a name or description. |

With both calibration permissions enabled, the client can change limits before writing values. After a partial write, upload the variables marked for verification first.

### Take control from the desktop

- To stop acquisition, select Monitor > Stop monitoring.
- **Disabling MCP does not stop an update already in progress.** Open Device > Firmware update to check progress or cancel.
- If the client cannot connect, check the access switch and executable path. Copy the configuration again after moving a portable installation. For further help, follow the troubleshooting steps in Copy setup guide.
