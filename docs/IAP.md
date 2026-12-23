# IAP firmware update protocol

[简体中文](IAP协议.md) · English

## Scope and conventions

The host splits a BIN image into frames and initiates **every operation**. A device processes one request and waits for the next. A reboot into the Bootloader is part of the handshake. Devices never broadcast at startup.

The host uses stop-and-wait. Advance only on a successful ACK matching the current request. A device may send at most one response per request, either progress or a final result. Completion alone never triggers transmission. Cache completed operations for the session so repeats cannot cause another erase, write or reboot.

All multibyte fields are **big-endian**. Lengths and inclusive zero-based offsets count 8-bit bytes regardless of the device’s native C storage unit. H and L designate high and low bytes. `byte1` is the most significant byte. Examples use station `0x00`. Each device has a fixed address.

Validate in this order: station, length, CRC16, then stage and payload. Silently ignore another station. Return a length error if the calculated frame length differs from the received length.

## Common frame format

L is the actual payload length. Total length is `L + 7`, including a five-byte header and two CRC bytes.

| Byte offset | Bytes | Field | Description |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | See stage table |
| `2` | 1 | Payload length H | High byte of payload length |
| `3` | 1 | Payload length L | Low byte of payload length |
| `4` | 1 | Station | Fixed device address, e.g. `0x00` |
| `5 .. 4 + L` | `L` | Payload | Stage-specific contents |
| `5 + L` | 1 | `CRCH` | Frame CRC16 high byte |
| `6 + L` | 1 | `CRCL` | Frame CRC16 low byte |

| Stage code | Stage name | Purpose |
| --- | --- | --- |
| `0x00` | Handshake | Reboot into IAP if required. Confirm write mode and block size when ready. |
| `0x01` | Image information | Frame count, ROM length and ROM CRC32 |
| `0x02` | Data | Frame number and BIN bytes. Device echoes the number. |
| `0x03` | Transfer complete | Check completeness and received CRC32, then return result. |
| `0x04` | Erase | Return result on request after erase. |
| `0x05` | Write | Return result on request after bulk programming. |
| `0x06` | Verify | Return result on request after readback CRC32 verification. |
| `0x07` | Restart and confirm APP readiness | Reset after successful verification. Acknowledge when APP communication is ready. |
| `0xFF` | General error | Frame check or function code error |

## CRC parameters

Both endpoints use the same algorithms. See `Crc.Crc16Modbus.Calculate` and `Crc.Crc32.Calculate` in [Crc.cs](../UniversalHost/Models/Communication/Crc.cs). The protocol sends CRC16-MODBUS results high byte first.

| Parameter | Frame CRC16 | ROM CRC32 |
| --- | --- | --- |
| Algorithm | CRC16-MODBUS | CRC32 with reflected polynomial `0xEDB88320` |
| Width | 16 bits | 32 bits |
| Reflected polynomial for right shifts | `0xA001` | `0xEDB88320` |
| Normal polynomial | `0x8005` | `0x04C11DB7` |
| Initial value | `0xFFFF` | `0xFFFFFFFF` |
| Input / output reflection (RefIn / RefOut) | `true / true` | `true / true` |
| Final XOR (XorOut) | `0x0000` | `0xFFFFFFFF` |
| Coverage | Function through end of payload including header, excluding CRC16 | Entire original ROM `.bin` file excluding IAP headers and frame CRC16 |
| Wire order | `CRCH CRCL`, high byte first | Four bytes, big-endian |
| Check value for ASCII `123456789` | `0x4B37` | `0xCBF43926` |

## ROM segmentation

The device specifies B, the maximum BIN bytes per data frame, excluding the frame number, header and CRC16. Require `1 <= B <= 1400`. R is the original .bin file size. Reject an empty file before opening communication or sending a handshake.

```text
frame_count  = ceil(R / B)
rom_offset   = i * B
N            = min(B, R - rom_offset)
data_length  = N + 4             // BIN bytes plus frame number
frame_length = N + 11            // header, payload and CRC16
```

Use `0 <= i < frame_count`. Never pad the last frame. For R = 3000 and B = 1400, frames 0, 1 and 2 carry 1400, 1400 and 200 bytes respectively.

## Update sequence

### Enter the Bootloader if needed

1. Send the handshake immediately and repeat every 0.5 s until success or the host handshake deadline.
2. If the running program supports IAP directly, check busy state and acknowledge when available without resetting.
3. Otherwise, after validating the handshake and checking availability, reboot directly into the Bootloader. Do not acknowledge success before reset. Ignore repeated handshakes while switching, without repeating the boot selection or reset.
4. Once the Bootloader is running and communication is ready, respond to a repeated handshake with the current write mode and block size. While awaiting image information, replay that ACK on duplicate handshakes.
5. Continue immediately after success. No further handshake is needed.

The device has no fixed handshake retry count. The host budget covers reset, IAP startup and communication initialization. After a receive timeout keep the Bootloader reachable. If flash has not been written, restart the APP boot timeout where applicable.

### Per-frame programming (bit 0 set)

1. Complete the handshake.
2. Send image information. Check metadata and capacity and acknowledge without erasing.
3. Request erase and wait for success.
4. Send one numbered data frame at a time. Program or buffer it and acknowledge that number before continuing. There is no separate Write request.
5. Request Transfer complete and check frame count, received length and stream CRC32.
6. Request Verify. Flush the final programming unit, read back and verify CRC32 before success.
7. Request Restart every 0.5 s. After successful verification the device commits the boot target, closes communication and resets without a pre-reset success ACK.
8. A repeated request receives success once APP communication is ready. Combine this with the preceding results to decide whether the update succeeded.

### Bulk programming (bit 0 clear)

1. Complete the handshake.
2. Send image information and check metadata, capacity and staging resources.
3. Send and stage each frame, waiting for its numbered ACK.
4. Request Transfer complete and check count, received length and stream CRC32. Do not erase yet.
5. Request erase and wait for success.
6. Request Write to program the staged BIN and wait for success.
7. Request Verify and check target readback CRC32.
8. Request Restart every 0.5 s. Commit boot selection, close communication and reset without acknowledging success before reset.
9. Wait for the running APP to acknowledge a repeated request and verify all prior steps succeeded.

### Bootloader listening window

After handshake-triggered entry, listen longer than 0.5 s plus initialization time to avoid a reset loop. Wait for image information after acknowledging.

If restart after programming passes through the Bootloader again, a Bootloader without prior session context silently ignores valid stage `0x07` requests. Keep the startup timer running and jump to the APP. The host continues polling every 0.5 s until the APP responds.

The ordinary initial listening timeout permits booting a valid APP only on normal startup before handshake-triggered entry or a session. Do not apply it to an interrupted transfer or flash operation. Remain reachable for a complete new update.

## Timeouts, retries and recovery

### Host waiting rules

| Request | Retry interval | Wait limit |
| --- | --- | --- |
| Handshake including any reboot into Bootloader | Same handshake every 0.5 s | Host budget covering reset, IAP startup and communication setup |
| Image information, data, transfer complete | Host receive timeout | Configured retry count without a separate stage deadline |
| Erase, write, verify | Same request every 0.5 s | Individual stage timeout. Restart on a valid new progress maximum. Without progress this limits total duration. |
| Restart and confirm APP readiness | Same request every 0.5 s | Restart deadline covering reset, APP startup and communication setup |

The default handshake budget is 5 s. Never stop handshake or long operations early using the data-frame retry count. For count-limited requests, K retries means at most K additional sends after the first attempt. Progress updates cannot change the polling cadence. On slow serial links allow actual transmission, a complete response window and half-duplex turnaround before queuing more traffic.

Advance immediately after a matching successful response. Normal data frames may be about 1 ms apart. Ignore ACKs for other stages or numbers. Report failure and stop at the applicable limit. The host decides whether to restart.

### Progress and inactivity

Each of stages `0x04`, `0x05` and `0x06` independently supports optional progress. There is no handshake flag, enable command or timeout mode switch. All other stages retain their ordinary ACK rules.

- An unfinished operation may respond with `00 xx` where xx is an integer percentage from `0x00` through `0x64`. Skipping percentages or sending only the final result is allowed. Report real work within the current stage, never inflate progress or move backwards.
- After a progress reply, store completion without transmitting until another request. A completed operation returns its cached result.
- On the first request of each stage, initialize the maximum to zero and start its configured timeout. This limits uninterrupted time without progress. There is no additional total deadline.
- Only a valid, in-time response matching function, station, length, CRC16 and stage with a percentage **strictly above the previous maximum** restarts the full interval from reception.
- Initial zero, duplicates, decreases, other stages, invalid frames and reserved `0x0065..0x00FE` values cannot extend the deadline or lower the maximum.
- Without progress the initial deadline limits total operation time. Stop if no higher percentage or final result arrives by the current deadline. Repeated equal values show responsiveness only.
- **`0x0064` (100%) still requires a final result.** Continue polling under the same timeout. Only `0x00FF` means success, even without prior progress. Stop on a matching final error.
- Use a monotonic clock and maintain the retry schedule separately from the deadline.

For a 10 s timeout, 20% at second 8 moves the deadline to second 18. Another 20% at second 12 leaves it unchanged. Blocking devices need not respond immediately or every 0.5 s. Budget for the longest blocking step, slowest 1% increment, request delay, communication, scheduling and turnaround. Work without an integer increase can still time out. If progress is impossible, allow enough time for the final result.

### Duplicate requests on the device

- During an operation, never repeat it or acknowledge success early. Ignore repeats if progress is unsupported. Otherwise return the latest percentage, even if unchanged.
- After blocking, identical validated pending requests for the same session and stage may be coalesced into one current progress or final response. Skip obsolete progress. Preserve other commands and partial frames. Handle new handshakes, other stages and invalid frames normally.
- Never reuse an already answered request to send another result. Do not push periodic or completion messages.
- Cache both success and failure. Replay a completed operation’s result even in a later stage. For example, a late Erase during Write receives the stored Erase result.
- Accept each data frame in sequence once. Replay the numbered ACK for an accepted duplicate without writing, counting or accumulating CRC32 again.
- Reject out-of-state requests without advancing. Invalid format or parameters must never trigger hardware actions. The Bootloader exception for `0x07` is detailed below.

### Restarting and handling errors

A valid handshake while awaiting information replays the ACK. Ignore it during shutdown or reset, regardless of which request triggered reset. It cannot cancel reset. At other stages cancel remaining work, release temporary resources and clear image metadata, frame counters, received length, CRC state and cached results. Check availability and establish a new session without waiting for expiry. If hardware cannot stop immediately, finish the indivisible step and then process the handshake without continuing the old flow.

Frame CRC16 or format errors return general errors while retaining accepted progress for retry. Count, length, ROM CRC32 and storage failures stop subsequent actions. Save and replay the failure until a new valid handshake. Do not automatically erase, write, reset or roll back a partially programmed image. Stay reachable for a complete new update and still require a Restart request after verification.

An optional receive idle timeout defaults to 10 s. It may release resources while awaiting a new request. Never abort a running long operation with this timer. Restart it after completion. Expiry does not restore fresh-boot status.

Match responses by station, stage and session state. Isolate unrelated endpoints at the transport layer. Stage `0x07` has no sequence number, firmware identifier or persistent boot acknowledgment cache.

## Stage 0x00 — Handshake

### Host request

Two payload bytes, nine bytes total. Validate station, length, CRC16 and handshake data before checking busy state.

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x00` | `0x00` | `0x02` | `0x00` | `0xAA 0xAA` | `CRCH CRCL` |

### Device acknowledgment

| Byte offset | Field | Contents |
| --- | --- | --- |
| `0` | Function | `0x01` |
| `1` | Stage | `0x00` |
| `2` | Payload length H | `0x00` |
| `3` | Payload length L | `0x04` |
| `4` | Station | `0x00` |
| `5` | Acknowledgment | `0x00` |
| `6` | Flags | `bit0` selects write mode. Other bits reserved. |
| `7` | Block size H | Supplied by device |
| `8` | Block size L | Supplied by device |
| `9` | Frame CRC high byte | `CRCH` |
| `10` | Frame CRC low byte | `CRCL` |

| Bit | Value `0` | Value `1` |
| --- | --- | --- |
| `bit0` | Bulk write | Per-frame write |

Clear reserved bits 1–7 when sending and ignore them when receiving. Progress consumes no flag. Reset previous progress on a new session. The two size bytes form a big-endian uint16. Payload length is `0x0004` and total length is 11. Stop with an error for invalid data or B outside 1–1400. Bootloader entry is device-specific and has no handshake flag.

### Busy

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x00` | `0x00` | `0x02` | `0x00` | `0xFF 0xFF` | `CRCH CRCL` |

Stop and report busy if the running controller cannot update. Check availability for every new session and prevent re-entry to the operating state between approval and flash operations.

### Invalid handshake

Return `0x0104` for data other than `AA AA`.

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x00` | `0x00` | `0x02` | `0x00` | `0x01 0x04` | `CRCH CRCL` |

## Stage 0x01 — Image information

### Host request

Three 32-bit fields, payload `0x000C`, 19 bytes total.

| Byte offset | Bytes | Field | Contents / byte order |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x01` |
| `2` | 1 | Payload length H | `0x00` |
| `3` | 1 | Payload length L | `0x0C` |
| `4` | 1 | Station | `0x00` |
| `5 .. 8` | 4 | Frame count | `byte1 byte2 byte3 byte4`, big-endian |
| `9 .. 12` | 4 | ROM length | `byte1 byte2 byte3 byte4`, big-endian |
| `13 .. 16` | 4 | ROM CRC32 | `byte1 byte2 byte3 byte4`, big-endian |
| `17` | 1 | Frame CRC high byte | `CRCH` |
| `18` | 1 | Frame CRC low byte | `CRCL` |

### Accepted

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x01` | `0x00` | `0x01` | `0x00` | `0x00` | `CRCH CRCL` |

One payload byte, eight bytes total. Check basic parameters before comparing session metadata. Verify capacity and staging availability. **Do not erase.** Wait for Erase in per-frame mode or Data in bulk mode.

### Invalid ROM length

Zero or larger than the target flash region.

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x01` | `0x00` | `0x01` | `0x00` | `0xF0` | `CRCH CRCL` |

### Invalid frame count

Count differs from `ceil(R/B)`.

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x01` | `0x00` | `0x01` | `0x00` | `0xF1` | `CRCH CRCL` |

### Conflicting image information

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x01` | `0x00` | `0x01` | `0x00` | `0xF2` | `CRCH CRCL` |

Replay the established result for identical information without reallocating or erasing. Conflicting metadata returns `0xF2` without replacing the original. Retain errors for duplicates. The host must stop and issue a new handshake to cancel the old session and restart.

## Stage 0x02 — Data

### Host request

| Byte offset | Bytes | Field | Contents / notes |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x02` |
| `2 .. 3` | 2 | Payload length | `N + 4`, big-endian |
| `4` | 1 | Station | `0x00` |
| `5 .. 8` | 4 | Current frame number | Big-endian |
| `9 .. 8 + N` | `N` | BIN data | `N` BIN bytes for this frame |
| `9 + N` | 1 | Frame CRC high byte | `CRCH` |
| `10 + N` | 1 | Frame CRC low byte | `CRCL` |

Total length is `N + 11`. Accept new data only at the next expected number and with the specified segment length. Reject skipped or out-of-range numbers. Retries must preserve number, length and bytes. Never pad the last frame.

Per-frame mode requires successful erase. Write or copy the frame to the programming-unit buffer. Bulk mode stages frames after the information ACK. Acknowledge only after processing. If a flash unit exceeds one frame, acknowledge after buffering without waiting for more data, or stop-and-wait will stall. Flush all buffered bytes before verification success.

### Accepted frame

| Byte offset | Bytes | Field | Contents / byte order |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x02` |
| `2` | 1 | Payload length H | `0x00` |
| `3` | 1 | Payload length L | `0x05` |
| `4` | 1 | Station | `0x00` |
| `5 .. 8` | 4 | Frame number | Big-endian |
| `9` | 1 | Response | `0x00` |
| `10` | 1 | Frame CRC high byte | `CRCH` |
| `11` | 1 | Frame CRC low byte | `CRCL` |

### Invalid frame number

| Byte offset | Bytes | Field | Contents / byte order |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x02` |
| `2` | 1 | Payload length H | `0x00` |
| `3` | 1 | Payload length L | `0x05` |
| `4` | 1 | Station | `0x00` |
| `5 .. 8` | 4 | Frame number | Big-endian |
| `9` | 1 | Response | `0x01` |
| `10` | 1 | Frame CRC high byte | `CRCH` |
| `11` | 1 | Frame CRC low byte | `CRCL` |

### Frame write failure

| Byte offset | Bytes | Field | Contents / byte order |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x02` |
| `2` | 1 | Payload length H | `0x00` |
| `3` | 1 | Payload length L | `0x05` |
| `4` | 1 | Station | `0x00` |
| `5 .. 8` | 4 | Frame number | Big-endian |
| `9` | 1 | Response | `0x02` |
| `10` | 1 | Frame CRC high byte | `CRCH` |
| `11` | 1 | Frame CRC low byte | `CRCL` |

Responses contain five payload bytes, 12 total. Cache a per-frame write failure and replay it for that number. Stop and perform a new handshake before restarting.

## Stage 0x03 — Transfer complete

### Host request

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x03` | `0x00` | `0x02` | `0x00` | `0x00 0x00` | `CRCH CRCL` |

Check all frames, byte count against ROM length and stream CRC32 against the image information.

### Device result

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x03` | `0x00` | `0x02` | `0x00` | `0x00 0xFF` | `CRCH CRCL` |

Success confirms complete reception and correct stream CRC32 only. Await Verify in per-frame mode or Erase in bulk mode. Do not initiate a hardware operation automatically. Return `0x0100` for count or length mismatch and `0x0101` for CRC32 mismatch. Cache the result.

## Common operation requests and results

Stages `0x03..0x06` use two zero request bytes. Any other value returns `0x0104` without executing. Echo the stage in responses. Requests, progress and results are nine bytes total. Restart uses the same final-result layout. Transfer complete and Restart never report progress.

| Byte offset | Field | Device response |
| --- | --- | --- |
| `0` | Function | `0x01` |
| `1` | Stage | Request stage code |
| `2 .. 3` | Payload length | `0x0002` |
| `4` | Station | Fixed device address, e.g. `0x00` |
| `5 .. 6` | Progress or result | Two-byte big-endian value below |
| `7 .. 8` | Frame CRC16 | `CRCH CRCL` |

| Result | Meaning |
| --- | --- |
| `0x0000..0x0064` | Optional stage progress 0–100% for `0x04`, `0x05` or `0x06` only. Does not confirm completion. |
| `0x0065..0x00FE` | Reserved. Neither progress nor success. |
| `0x00FF` | Success. Operation complete. |
| `0x0100` | Frame count or received length mismatch |
| `0x0101` | Received BIN or target readback CRC32 mismatch |
| `0x0102` | Storage, erase, programming, readback or boot target commit failed |
| `0x0103` | Request invalid in current state |
| `0x0104` | Invalid request parameters |

Results `0x0100..0x0102` terminate further update actions and are replayed on repeats. State and parameter errors reject only the request and preserve valid progress.

## Stage 0x04 — Erase

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x04` | `0x00` | `0x02` | `0x00` | `0x00 0x00` | `CRCH CRCL` |

In per-frame mode require valid metadata and no data yet. In bulk mode require successful Transfer complete before erasing. Apply the long-operation polling and duplicate rules. Cache `0x00FF` on success or `0x0102` on failure. After success wait for Data or bulk Write respectively.

## Stage 0x05 — Write

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x05` | `0x00` | `0x02` | `0x00` | `0x00 0x00` | `CRCH CRCL` |

Bulk mode only, after successful Transfer complete and Erase. Program the staged BIN once. Apply the long-operation rules and cache `0x00FF` or `0x0102`. Await Verify after success. In per-frame mode reject with `0x0103`.

## Stage 0x06 — Verify

| Function | Stage | Length H | Length L | Station | Payload | Frame CRC |
| --- | --- | --- | --- | --- | --- | --- |
| `0x01` | `0x06` | `0x00` | `0x02` | `0x00` | `0x00 0x00` | `CRCH CRCL` |

Per-frame mode requires Transfer complete and must flush the final partial programming unit first. Bulk mode requires successful Write. Read exactly R bytes from target storage and compare CRC32 with the advertised value. Checking the receive buffer alone is insufficient.

Progress includes tail programming and readback. Cache `0x00FF` on success, `0x0101` on CRC mismatch or `0x0102` on tail write or readback failure. Apply the same polling and replay rules. Wait for Restart without closing communication or resetting automatically.

## Stage 0x07 — Restart and APP readiness

### Host request

| Byte offset | Bytes | Field | Contents |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x07` |
| `2 .. 3` | 2 | Payload length | `0x0002` |
| `4` | 1 | Station | Example `0x00` |
| `5 .. 6` | 2 | Request parameters | Fixed `0x00 0x00` |
| `7 .. 8` | 2 | Frame CRC16 | `CRCH CRCL` |

Two zero bytes, nine total. No target mode or sequence number. Other parameters return `0x0104` without resetting. Repeat every 0.5 s to request restart and then probe readiness.

### APP result

| Byte offset | Bytes | Field | Contents |
| --- | --- | --- | --- |
| `0` | 1 | Function | `0x01` |
| `1` | 1 | Stage | `0x07` |
| `2 .. 3` | 2 | Payload length | `0x0002` |
| `4` | 1 | Station | Example `0x00` |
| `5 .. 6` | 2 | Result | APP ready `0x00FF` or error from common table |
| `7 .. 8` | 2 | Frame CRC16 | `CRCH CRCL` |

A matching `0x00FF` confirms **only that the APP is running and communicating**. It cannot distinguish an ordinary boot from an update or identify the image. Require all prior information, transfer, erase, programming where applicable and verification results before reporting update success.

### Device state transitions

| Current state | Action on valid restart request |
| --- | --- |
| Target verified, awaiting restart | Commit valid image and APP boot selection, close communication and reset. No success before reset. |
| Restart accepted, shutting down communication or resetting | Ignore duplicates. Do not recommit or acknowledge early. Handshake cannot cancel restart. |
| Bootloader with no prior update context | Silently ignore. Continue Bootloader timeout and jump to APP without replying or resetting. |
| APP running and communicating with no prior update session since boot | Reply `0x00FF` without resetting or checking whether this is the newly written image. |
| Other states including handshake only, transfer, erase, programming, verification in progress, aborted or cancelled sessions | Return `0x0103` without resetting or reporting success. |

Shutdown or reset takes precedence over every other state. Never acknowledge boot success before reset. If image commit or APP selection fails, return `0x0102` before reset, keep communication open and do not reset. Stop on the host. If retrying, start a complete update with a new handshake.

### No previous session

Set the session flag on successful handshake acknowledgment and clear it only on actual reset. Cancellation and idle expiry free resources but retain the flag. Return `0x0103` after such an interruption. A freshly booted Bootloader ignores only valid zero-parameter requests and continues its own boot timer. A ready APP without prior session responds without writing flash or persisting an acknowledgment.

### Transport

See [transport rules](Transport.md) for UDP, serial COBS framing, physical limits, protocol exclusion and timing. Encode the entire serial frame including CRC16 and append `0x00`. UDP carries the unchanged frame. Filter peers, deliver complete frames and budget for reset, startup and communication initialization during both handshake and restart.

## Stage 0xFF — General errors

Device responses use function `0x01`, stage `0xFF`, length `00 02`, station (example `0x00`), the two bytes below and `CRCH CRCL`. Total length is nine bytes.

| Error | Payload byte 0 (offset 5) | Payload byte 1 (offset 6) |
| --- | --- | --- |
| Frame check error | `0xFF` | `0x00` |
| Function code error | `0xFE` | `0x00` |
| Length error | `0xFD` | `0x00` |
| Stage code error | `0xFC` | `0x00` |

## Planned work

Check firmware compatibility with the target to reduce selection of incorrect BIN files.
