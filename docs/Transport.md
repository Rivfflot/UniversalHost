# XCP and IAP transport rules

[简体中文](传输层约定.md) · English

## Scope

UniversalHost and the device use UDP or serial links. This document defines protocol selection, encapsulation, stream framing and link ownership. XCP commands, responses and DAQ content retain their existing definitions. See [IAP](IAP.md) for stages, parameters, replies, retries and ordering.

Lengths count 8-bit bytes. Offsets start at zero. H and L mean high and low bytes. A serial **raw frame** includes CRC16 before encoding. An **encoded frame** is the COBS output without its delimiter. A **wire frame** appends one zero delimiter. The transport function is distinct from XCP PID/CMD and IAP stage. CRC16 detects errors but provides no recovery, flow control or deduplication.

## Link capabilities and dispatch

| Link | XCP | IAP | Dispatch |
| --- | --- | --- | --- |
| UDP | Yes | Yes | Separate configured ports |
| Full-duplex serial | Yes | Yes, exclusive with XCP | First decoded byte |
| Half-duplex serial such as two-wire RS-485 | Prohibited | Host-driven stop-and-wait | First decoded byte |

Serial function `0x00` selects XCP and `0x01` selects IAP. The first wire byte is a COBS code. The decoded XCP function zero is independent of the wire delimiter.

Determine duplex from the physical link, never from the interface name alone. XCP permits unsolicited DAQ and asynchronous messages and requires full duplex on serial. Serial XCP is point-to-point without an added station address. IAP retains station and target validation.

## UDP

Use the configured remote IP and port to isolate each session. Do not add COBS, delimiters, the serial XCP function or its extra CRC16.

### XCP on UDP

```text
| LEN (2 bytes, little-endian) | CTR (2 bytes, little-endian) | XCP content (LEN bytes) |
```

- LEN includes PID/CMD and any alignment padding, excluding LEN and CTR. No uncounted trailing bytes are allowed. Packet length is `LEN + 4`.
- CTR is the existing wrapping 16-bit transport counter. It does not identify a command request.
- One datagram may carry multiple complete packets. Parse each using its own LEN and CTR. Never split a packet across datagrams.
- Internal XCP fields keep their protocol byte order.

### IAP on UDP

Send the original frame with function `0x01`, station, big-endian length and CRC16. The host parses multiple complete responses per datagram using each length. With 1400 BIN bytes, the payload is 1411 bytes. Adding 8 UDP and 20 IPv4 header bytes without options gives 1439 bytes, within Ethernet MTU 1500. Negotiate a smaller block at handshake for smaller path MTUs.

## Serial encapsulation

### XCP raw frame

N is the original XCP LEN, at least 1.

| Decoded offset | Bytes | Field | Meaning |
| --- | --- | --- | --- |
| 0 | 1 | Function | `0x00` |
| 1 .. 2 | 2 | LEN | N, little-endian |
| 3 .. 4 | 2 | CTR | Existing counter, little-endian |
| 5 .. 4 + N | N | XCP content | Original PID/CMD and subsequent data |
| 5 + N | 1 | CRCH | High byte |
| 6 + N | 1 | CRCL | Low byte |

Raw length is `N + 7`. LEN excludes function, LEN, CTR, CRC16, COBS overhead and delimiter. Never append padding after CRC16.

**Exactly one XCP packet per serial frame in both directions.** Give each command, success or error response, DAQ packet, event and service message its own function, LEN, CTR, CRC16, COBS encoding and delimiter. Never combine LEN/CTR units or share a single encoding across raw frames, even if UDP supports aggregation.

Normal CONNECT with content `FF 00`, LEN 2 and CTR 1:

```text
UDP packet:     02 00 01 00 FF 00
CRC16 input:    00 02 00 01 00 FF 00
CRC16 result:   0xEE5A
Raw (9):        00 02 00 01 00 FF 00 EE 5A
Encoded (10):   01 02 02 02 01 02 FF 03 EE 5A
Wire (11):      01 02 02 02 01 02 FF 03 EE 5A 00
```

### IAP raw frame

```text
| 0x01 | Stage | Payload length H | Payload length L | Station | Payload | CRCH | CRCL |
```

Keep the [IAP frame](IAP.md) intact. For L payload bytes the raw length is `L + 7`. Length, multibyte payload fields and CRC16 remain big-endian. Encode the complete frame once and append zero. No extra function or CRC is needed. Decode to the original complete frame without changing the meaning of L.

### Serial CRC16

Use `Crc.Crc16Modbus.Calculate` in [Crc.cs](../UniversalHost/Models/Communication/Crc.cs) for both protocols.

| Parameter | Value |
| --- | --- |
| Algorithm and width | CRC16-MODBUS, 16 bits |
| Reflected right-shift polynomial | `0xA001` |
| Normal polynomial | `0x8005` |
| Initial value | `0xFFFF` |
| RefIn / RefOut | true / true |
| XorOut | `0x0000` |
| Coverage | Function through end of content, including the complete header and excluding CRC16 itself |
| Result order | `CRCH CRCL`, high byte first |
| ASCII `123456789` | `0x4B37` |

Compute CRC over raw bytes including a zero function. Append the high and low bytes, COBS-encode, then append the delimiter. On receipt split, decode and verify. COBS codes and delimiters never enter the CRC calculation.

## COBS and continuous transmission

### Wire format

Both directions use `COBS(one complete raw frame including CRC16) + 0x00`.

```text
COBS(frame1) 00 COBS(frame2) 00 COBS(frame3) 00 ...
```

Only bytes 01–FF occur inside encoded frames. Each nonempty candidate must independently decode to one complete raw frame. Adjacent frames need no idle gap. Keep partial candidates through driver, DMA and task scheduling pauses until the delimiter arrives.

Send a separate synchronization `0x00` before the first wire frame of each new serial session and on the first transmission after device reset. Ignore empty candidates. This delimiter terminates stale data or discard mode and belongs to no frame or CRC. Continuous framing does not relax IAP stop-and-wait or turnaround rules.

### Standard COBS

Use [ordinary COBS](https://www.stuartcheshire.org/papers/COBSforToN/) without COBS/R, COBS/ZPE or custom variants.

- Codes `0x01..0xFE` precede code minus one nonzero bytes. Copy them and restore a zero only if another block follows.
- Code `0xFF` precedes 254 nonzero bytes. Copy them without restoring a zero.
- Never synthesize a zero after the final block. Preserve encoded trailing raw zeros as data.
- The sender retains a final empty `0x01` block after exactly 254 terminal nonzero bytes. A receiver may accept an equivalent omission if raw length and CRC16 validate.
- Check available input and output capacity before copying. Never read beyond a candidate.

Examples exclude delimiters and illustrate encoding only. Protocol frames still require their fields and CRC.

| Raw | Encoded |
| --- | --- |
| `00` | `01 01` |
| `11 22` | `03 11 22` |
| `11 00 22` | `02 11 02 22` |
| 254 copies of `11` | `FF` + 254 copies of `11` + `01` |

### Length and buffer limits

For M raw bytes including CRC16, reserve `M + floor(M / 254) + 1` encoded bytes and `M + floor(M / 254) + 2` wire bytes. These are upper bounds. For M below 254 the wire frame always adds two bytes.

Both endpoints must bound raw, encoded candidate and lower-level receive buffers independently. Cover every supported CTO, DTO and IAP frame. Never allocate without a cap based on untrusted LEN.

| Host protocol | Raw maximum | Encoded maximum | Wire maximum |
| --- | --- | --- | --- |
| XCP, LEN 1–65535 | 65542 | 65801 | 65802 |
| IAP, 1400 BIN bytes | 1411 | 1417 | 1418 |

The device may reduce the BIN limit to fit its wire buffer. The host serial driver uses 256 KiB and reads up to 4096 bytes per call. Allow the longest current wire transmission plus at least 1000 ms scheduling margin and turnaround allowance before expiring a partial frame.

## Serial reception and recovery

### Shared receive procedure

Treat input as a byte stream. Reads and FIFO/DMA notifications may contain partial, single or multiple frames.

1. Append nonzero bytes. On zero, finish the candidate and ignore it if empty.
2. Decode each nonempty candidate. On malformed encoding or output overflow discard it and resume immediately after the delimiter already consumed.
3. Dispatch by decoded function. XCP requires at least 8 bytes, little-endian LEN at offsets 1–2, LEN ≥ 1 and exact length LEN + 7. IAP requires at least 7 bytes, big-endian L at offsets 2–3 and exact length L + 7.
4. Enforce target, length, CRC16 and field checks. For IAP preserve station → length → CRC16 → stage/payload precedence and its error replies. Discard XCP length or CRC failures without execution.
5. Accept only valid requests or responses. Strip the serial function and CRC16 from XCP before delivering LEN/CTR/content. Deliver IAP intact.
6. Continue through the remaining input and keep the last unfinished candidate.

LEN validates decoded content only. Never search inside failed candidates for functions or split a candidate into multiple raw frames. Batching separately framed messages in one read or write is permitted.

### Resynchronization

- Never act on undecodable candidates or unknown functions. Silently discard when a safe error reply is impossible. Apply normal IAP validation to fully decoded IAP candidates.
- After a bad delimited frame, collect the next candidate immediately without skipping another delimiter.
- Before a delimiter, candidate overflow, receive overrun or partial timeout requires clearing the candidate and discarding through the next zero. Consume that delimiter before resuming.
- Inserted, damaged or missing delimiters can lose adjacent frames. The next intact delimiter restores alignment. CRC16 cannot detect every corruption or restore losses.
- Use partial timeout only for cleanup. Cover maximum frame transmission and driver and scheduling delays. A short UART idle interval is unsuitable.

### Continuous device reception

Process incoming bytes even without UART IDLE events. Use circular DMA, half/full notifications, FIFO interrupts or polling. IDLE may supplement these triggers. Batch codecs and CRC16 in bounded buffers on a low-priority task with controlled execution time. Incremental CRC during decoding is allowed. Verify the entire frame before commands, flash writes or accepting progress.

C2000 C28x must distinguish 16-bit addressable units from wire octets. Restrict values to 0–255 and count COBS lengths in octets. Native `sizeof` cannot directly supply wire lengths. Store one byte per 16-bit element or pack through platform byte access.

## Serial session exclusion

**Disconnect XCP before starting serial IAP. Block XCP throughout IAP.** Half duplex always prohibits XCP.

| Host state | Connect XCP | Start IAP |
| --- | --- | --- |
| Idle | Full duplex only | Yes |
| XCP connecting, connected or disconnecting | No duplicate | No |
| IAP preparing, active, cancelling or cleaning up | No | No duplicate |

Stop DAQ, heartbeat and all other XCP traffic, terminate tasks and release the port. Stopping monitoring or changing a UI flag is insufficient. Reject IAP until disconnected and prompt the user. Enforce mutual exclusion atomically in shared session logic across menus, shortcuts and other callers.

Allow one port owner, one reader and one ordered whole-frame writer. Clear stale traffic on transitions. Unlock only after cleanup on success, failure or cancellation. Never reconnect automatically or assume failure or cancellation returned the device to APP. UDP retains separate ports.

## Half-duplex IAP

The PC sends each request. The device sends at most one progress or final result. After reporting progress, cache completion until the next poll. Advance only on matched success and repeat pending requests at the [IAP interval](IAP.md). Never repeat hardware actions or change stage order.

Wait for actual transmission of the entire frame including the delimiter before reversing direction. Driver write completion alone is insufficient. Allow transceiver and adapter turnaround. Suppress unrelated traffic including XCP DAQ and heartbeat. Filter local echoes before accepting responses.

## Host timing and sampling

Schedule the queue and timeouts using actual serial bandwidth, encoded wire sizes and device timing. UDP settings cannot be copied directly. Full duplex needs no framing gaps.

### Timeout budget

```text
bits_per_char = 1 start bit + data bits + parity bits + stop bits
frame_time    = wire_bytes * bits_per_char / baud
```

8N1 uses 10 bits. Budget for queuing, encoding, request transmission, device decoding and processing, turnaround, response encoding and transmission, adapter transit, PC decoding and scheduling. Define the timer origin explicitly so queued unsent traffic cannot cause a device timeout.

At 115200 baud 8N1, a 1411-byte raw IAP frame takes up to 1418 wire bytes or about 123 ms for the request alone. Add the initial sync once. Separate partial frame cleanup, command response and IAP stage timeouts. Finish each physical transmission before retrying to avoid queue buildup.

### DAQ bandwidth

```text
one_way_bytes_per_second = baud / bits_per_char
M = LEN + 7
wire_bytes = encoded_bytes + 1
maximum_wire_bytes = M + floor(M / 254) + 2
DAQ_bytes_per_second = events_per_second * sum(wire_bytes per event)
```

At 115200 baud 8N1 the theoretical limit is 11520 bytes/s per direction. A single LEN 32 packet per event takes 39 raw bytes and 41 wire bytes, about 281 frames/s before other traffic and processing. Include all ODT frames, responses, asynchronous traffic, coding, CRC16, queuing and receiver capacity. Leave margin and use maximum encoded lengths for variable data. Budget full-duplex directions separately.

## Loss and exceptions

Discard malformed serial XCP frames without transport errors or automatic retries. Count CTR gaps and receive queue drops under existing diagnostics. Never retransmit lost real-time samples. Treat missing valid command responses as timeouts and leave recovery to XCP session logic. Never blindly resend side-effecting commands.

For IAP, check station, stage, frame number and result even with a correct CRC. Apply protocol retries and duplicate handling. After disconnect, cancellation or receive errors, stop traffic and release resources before starting another serial session.

## References

- [IAP protocol](IAP.md)
- [XCP commands and responses](../UniversalHost/Models/Communication/XcpProtocol.cs)
- [IAP encoding and response parsing](../UniversalHost/Models/Communication/IapProtocol.cs)
- [Shared CRC implementation](../UniversalHost/Models/Communication/Crc.cs)
- [XCP UDP framing and counters](../UniversalHost/Services/Communication/XcpService.cs)
- [Original COBS paper](https://www.stuartcheshire.org/papers/COBSforToN/)
