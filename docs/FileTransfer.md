# File transfer protocol

[简体中文](文件传输协议.md) · English

UniversalHost transfers small files to or from resource-constrained devices. The PC initiates every request and waits for its result before issuing another. Each device supports one file session at a time and sends at most one response per request.

| Direction | Sequence | Meaning of successful Finish |
| --- | --- | --- |
| Device → PC | Start → repeated Read → Finish | Device verified snapshot length and CRC32 and released it. PC may publish the temporary file. |
| PC → device | Start → repeated Write → Finish | Device verified staged length and CRC32 and committed the file to its destination. |

See [raw frames](#raw-frames), [commands](#commands), [retry rules](#retries-and-session-end) and the [test vector](#complete-exchange).

## Links and channels

- UDP shares the configured local and remote IAP addresses and ports. A single receiver validates peer IP and port before dispatching on the first byte. `0x02` carries exactly one file frame per datagram. `0x01` uses IAP multi-frame parsing. XCP uses separate ports.
- Serial uses one arbiter. Send a synchronization `0x00` before the first frame and ignore empty candidates. Send `COBS(raw frame including CRC16) + 0x00`. Split, decode and then inspect Function.
- On two-wire half-duplex RS-485 the PC releases the bus after its request. Both sides wait until the last delimiter has physically left the transmitter before reversing direction. Allow turnaround time before responding. The PC polls long operations.

IAP and file sessions are mutually exclusive on the device. During IAP, file Start returns `0x04`. During a file session, a valid IAP handshake receives the IAP busy response. See [transport](Transport.md) and [IAP](IAP.md).

Firmware defines the sources, destinations and directions available through `Channel`. Transfer file bytes unchanged.

## Raw frames

All numbers are unsigned and multibyte values are **big-endian**. Absolute offsets start at zero in 8-bit bytes. L counts from Channel through the last body byte. Total length is `L + 7`.

| Offset | Type or size | Field | Meaning |
| --- | --- | --- | --- |
| 0 | u8 | Function | `0x02` |
| 1 | u8 | Command | Same in request and response |
| 2 | u16 | L | 11 common bytes plus body length |
| 4 | u8 | Station | IAP station address |
| 5 | u16 | Channel | Echoed in response |
| 7 | u32 | RequestId | PC assigns per new request. Device echoes it. |
| 11 | u32 | SessionId | Ignored on Start request (may be zero). Device assigns on success. **Zero is valid.** Ignore on unsuccessful Start. Otherwise send and echo the current ID. |
| 15 | u8 | Flag / Status | `0xFF` for requests, status code for responses |
| 16 | L − 11 bytes | Body | Depends on command, direction of message and status |
| 5 + L | u16 | FrameCrc16 | Covers first 5 + L bytes, high byte first |

Both IDs increment independently modulo 2³², wrapping from `0xFFFFFFFF` to zero. Devices boot without a session. Serial and LAN transit delays are assumed much shorter than reboot time. Each allocator may restart at a fixed ID without cross-reboot duplicate protection.

### Checksums

| Field | Input and parameters | ASCII `123456789` in wire order |
| --- | --- | --- |
| FrameCrc16 | CRC16-MODBUS over raw header and data. Initial `0xFFFF`, reflected polynomial `0xA001`, final XOR `0x0000` | `4B 37` |
| FileCrc32 | Entire original file in order, each byte once. Initial `0xFFFFFFFF`, reflected polynomial `0xEDB88320`, final XOR `0xFFFFFFFF` | `CB F4 39 26` |

Both use RefIn and RefOut true. Carry CRC32 state across blocks and apply final XOR only at EOF. Exclude COBS codes and delimiters from frame CRC. See [CRC implementation](../UniversalHost/Models/Communication/Crc.cs).

## Commands

Bodies start at offset 16 and contain consecutive fields in transmission order. L includes the 11 common bytes. For Read responses and Write requests, `N = L - 15` counts raw file bytes.

| Command | PC request | Successful response (0x00) |
| --- | --- | --- |
| `0x00` Start | `Direction:u8 TotalLength:u32 MaxBlockLen:u16` (L=18) | `TotalLength:u32 BlockLenLimit:u16` (L=17) |
| `0x01` Read | `Offset:u32 Length:u16` (L=17) | `Offset:u32 Data[N]` (L=15+N, N=Length) |
| `0x02` Write | `Offset:u32 Data[N]` (L=15+N) | `NextOffset:u32` (L=15, Offset+N) |
| `0x03` Finish | `TotalLength:u32 FileCrc32:u32` (L=19) | Empty (L=11) |
| `0x04` Cancel | Empty (L=11) | Empty (L=11), cancelled |

Read status first. Only Read/Write error `0x07` includes `NextOffset:u32` (L=15). All other defined non-success responses have empty bodies (L=11), including `0x0A` and `0x0B`.

### Start and block negotiation

- Direction 0, device → PC. Send TotalLength zero. The device pins a complete nonempty snapshot and returns its actual length. Return `0x01` while recording. Each offset must yield identical bytes throughout the session.
- Direction 1, PC → device. Send a positive file length. The device checks channel permissions, operating state and capacity, prepares staging and echoes the length. Return `0x02` if writes are temporarily unavailable or `0x03` for insufficient space.

Check local length before converting to uint32. Valid lengths are 1 through `0xFFFFFFFF` bytes subject to device and channel limits. MaxBlockLen is the PC limit, 1–1400. Return the minimum of MaxBlockLen, device limit and link limit. Before accepting SessionId and starting at offset zero, verify `1 <= BlockLenLimit <= MaxBlockLen`, valid total length and an exact length echo for writes.

### Sequential transfer and completion

1. Track contiguous confirmed bytes independently. For new blocks require Offset equal to the device’s contiguous offset and `1 <= N <= BlockLenLimit`. Check `Offset <= TotalLength` before `N <= TotalLength - Offset` to avoid unsigned overflow. Send only remaining bytes in the final block.
2. On Read, echo Offset. The PC checks offset and actual length against the request before writing its temporary file. On Write, return NextOffset after accepting the whole block. Advance only after verifying it equals Offset + N.
3. At TotalLength send Finish. Verify requested length, contiguous count and whole-file CRC32 against the transmitted snapshot or staged file. Release or commit as specified above.

### Status codes

| Hex | Meaning | PC action |
| --- | --- | --- |
| 00 | Success | Validate the command-specific response before advancing |
| 01 | Source not ready | Retry Start with a new RequestId |
| 02 | Writes temporarily blocked | Wait until allowed and start with a new ID |
| 03 | Staging full | Report capacity error and restart after correction |
| 04 | File or IAP session busy | Wait and start with a new ID |
| 05 | Invalid parameters or unsupported channel/direction | Check request and channel capabilities |
| 06 | Invalid or expired session, or wrong phase | Stop and check session and phase. Restart invalid sessions. |
| 07 | Offset mismatch | Use NextOffset for diagnosis only. Never skip unconfirmed bytes. |
| 08 | Finish length or CRC32 mismatch | Report integrity failure |
| 09 | Read, write or commit failed | Report operation failure |
| 0A | Processing | Poll after the configured interval with the same RequestId |
| 0B | Cancel only, commit in progress | Stop cancelling. Resend Finish with its original ID to query commit. |

### Reception and matching

Validate UDP peer and boundaries or split and decode serial COBS first. Dispatch by Function. Silently discard wrong station, L outside 11–1415, actual length other than L + 7 or bad CRC16. Devices process only flag `0xFF` and silently ignore unknown commands without changing state. The PC ignores requests including echoes. Require correct body layout, known status and matching peer, station, Channel, Command, RequestId and (except Start) SessionId. Accept only one final result for the outstanding request.

## Retries and session end

Preserve pending parameters and data, for example by retaining the transmit buffer. Byte-identical retries are not required. The device uses the first valid request actually received and need not compare bodies.

- After loss, retry with the original RequestId. Identify duplicates by peer, station, Channel, Command, SessionId (except Start) and RequestId.
- Detect repeated Start before checking busy. Replay the original session, negotiation or failure without allocating again.
- For the last accepted Read or Write, replay the same snapshot bytes or NextOffset from saved or reconstructed results. Write, accumulate CRC and advance only once.
- Return `0x0A` while processing and retain the final result for the next matching poll.
- Retain Finish and Cancel results throughout the retry window even after releasing resources. Repeated Finish only queries an ongoing commit. Report **commit outcome unknown** if Finish retries expire without a final result.
- Before commit, cancellation or idle expiry releases snapshots and discards staging. After expiry or reset restart with a new session at zero.
- During commit, Cancel returns only `Command=0x04, Status=0x0B, L=11` with the Cancel RequestId. This ends Cancel. Preserve data, continue committing once and allow the original Finish to query status.

Agree on response timeout, poll interval, retries, result retention and idle expiry for each deployment. Retention must cover all retries. Half-duplex budgets include actual transmission, turnaround, processing, complete response and scheduling margin.

## Complete exchange

PC → device, station 0, writable channel 1, SessionId 7. ASCII `123456789` fits in one block of limit 16. Hex strings include the final two CRC16 bytes. Decode them directly to obtain UDP payloads.

```json
[
  {
    "step": "Start",
    "request": "02 00 00 12 00 00 01 00 00 00 01 00 00 00 00 FF 01 00 00 00 09 00 10 E8 B5",
    "response": "02 00 00 11 00 00 01 00 00 00 01 00 00 00 07 00 00 00 00 09 00 10 96 AD"
  },
  {
    "step": "Write at offset 0 and confirm next offset 9",
    "request": "02 02 00 18 00 00 01 00 00 00 02 00 00 00 07 FF 00 00 00 00 31 32 33 34 35 36 37 38 39 1F 01",
    "response": "02 02 00 0F 00 00 01 00 00 00 02 00 00 00 07 00 00 00 00 09 08 71"
  },
  {
    "step": "Finish while commit is pending",
    "request": "02 03 00 13 00 00 01 00 00 00 03 00 00 00 07 FF 00 00 00 09 CB F4 39 26 56 20",
    "response": "02 03 00 0B 00 00 01 00 00 00 03 00 00 00 07 0A DA B5"
  },
  {
    "step": "Cancel during commit, then continue committing",
    "request": "02 04 00 0B 00 00 01 00 00 00 04 00 00 00 07 FF 28 33",
    "response": "02 04 00 0B 00 00 01 00 00 00 04 00 00 00 07 0B AF 32"
  },
  {
    "step": "Repeat Finish to retrieve the result",
    "request": "02 03 00 13 00 00 01 00 00 00 03 00 00 00 07 FF 00 00 00 09 CB F4 39 26 56 20",
    "response": "02 03 00 0B 00 00 01 00 00 00 03 00 00 00 07 00 DD 35"
  }
]
```

## Frame sizes and integration tests

| Maximum N = 1400 | Bytes | Calculation |
| --- | --- | --- |
| Read success or Write request L | 1415 | 11 + 4 + N |
| Raw frame / UDP payload | 1422 | L + 7 |
| IPv4 without options | 1450 | 1422 + 8 + 20 |
| Serial upper bound | 1429 | 1422 + floor(1422/254) + 2 including delimiter, excluding initial sync |

This leaves 50 bytes at MTU 1500. Reduce block size for smaller paths, larger headers or serial, SPI and buffer limits. F28335/C28x must explicitly convert 16-bit address units to wire octets.

Verify these cases during integration.

1. A recording initially returns 01. A new Start ID obtains a pinned snapshot once ready. Publish only after verification.
2. Read-only target, blocked state and insufficient space return 05, 02 and 03 respectively without entering Write.
3. Transfer 1401 bytes both ways as 1400 + 1 at offsets 0 and 1400. CRC32 covers exactly 1401 bytes.
4. Drop successful Start, data and Finish responses. Recover by replay without duplicate allocation, accounting or commit.
5. Lose the first Write and retry its ID with different bytes. For valid session, offset, length and CRC, accept the received bytes and return NextOffset.
6. Stale sessions, echoes, damaged CRC16 and wrong lengths leave progress unchanged while waiting.
7. Offset gaps return 07 with the contiguous offset. Wrong final CRC32 returns 08. Neither indicates success.
8. Check cleanup on pre-commit cancellation, expiry and reset. Expired sessions cannot resume.
9. Cancel during commit returns 0B. Retry Finish for pending or final status without repeating commit.
10. A valid CRC16 request with command `0x7F` gets no reply. The next legal request continues normally.
11. Check shared UDP dispatch, mutual busy responses and half-duplex turnaround with at most one reply per request.
12. Measure transfer time, response margin and real-time workload with the largest recording at the lowest supported baud rate before choosing deployment settings.
