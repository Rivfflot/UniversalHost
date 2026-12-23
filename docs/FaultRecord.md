# Fault recording data layout

[简体中文](故障录波结构体定义.md) · English

## Conventions

All supported targets and the host use **little-endian** integers and floating-point values. Big-endian recordings are currently unsupported. All lengths are in 8-bit bytes. Offsets start at zero and ranges include both ends. Header offsets refer to the recording start. Channel offsets refer to the start of each entry.

Each channel has a circular buffer of `record_length` samples. Devices must adapt native representations to the sizes below. In particular, C28x must never publish type codes 0, 1 or 2.

## Overall layout

| Order | Section | Bytes | Contents |
| --- | --- | --- | --- |
| 1 | `header` | 50 | Identification, dimensions, rate, write index and reserved fields |
| 2 | `channel_info[channel_num]` | `38 * channel_num` | One name, type and reserved area per channel |
| 3 | `data` | Depends on sample types and count | Consecutive arrays in channel order |

```text
data_offset = 50 + 38 * channel_num
```

No padding is allowed between fields or sections. Use `#pragma pack(1)` or `__attribute__((packed))` and verify all sizes and offsets before uploading memory directly.

## Header (50 bytes)

| Offset | Bytes | Field | Type | Meaning |
| --- | --- | --- | --- | --- |
| 0 .. 3 | 4 | `magic` | uint32 | `0x52454344` (RECD), stored as `44 43 45 52` |
| 4 .. 5 | 2 | `channel_num` | uint16 | Number of channels |
| 6 .. 9 | 4 | `sample_rate` | uint32 | Samples per second (Hz) |
| 10 .. 13 | 4 | `record_length` | uint32 | Capacity per channel in samples |
| 14 .. 17 | 4 | `current_index` | uint32 | Next write position and first chronological read position. The preceding slot holds the latest sample. |
| 18 .. 49 | 32 | `rsvd` | uint16[16] | Reserved |

Total: `4 + 2 + 4 + 4 + 4 + 2 * 16 = 50` bytes.

## Channel information (38 bytes per channel)

| Entry offset | Bytes | Field | Type | Meaning |
| --- | --- | --- | --- | --- |
| 0 .. 19 | 20 | `name` | char[20] | Null-terminated ASCII string |
| 20 .. 21 | 2 | `type` | uint16 | Type code below |
| 22 .. 37 | 16 | `rsvd` | uint16[8] | Reserved |

Total: `20 + 2 + 2 * 8 = 38` bytes per entry.

### Names

Generate names from `CHANNEL_LIST` identifiers. At compile time check that each fits in 20 bytes including the terminator. Allow at most 19 ASCII characters. Stop at the first `\0` and ignore later bytes.

### Type codes

| Decimal | Type | Bytes per sample | Representation |
| --- | --- | --- | --- |
| 0 | bool | 1 | `0x00` false, `0x01` true |
| 1 | s8 | 1 | Signed 8-bit integer |
| 2 | u8 | 1 | Unsigned 8-bit integer |
| 3 | s16 | 2 | Signed 16-bit integer |
| 4 | u16 | 2 | Unsigned 16-bit integer |
| 5 | s32 | 4 | Signed 32-bit integer |
| 6 | u32 | 4 | Unsigned 32-bit integer |
| 7 | float | 4 | IEEE 754 binary32 |
| 8 | s64 | 8 | Signed 64-bit integer |
| 9 | u64 | 8 | Unsigned 64-bit integer |
| 10 | double | 8 | IEEE 754 binary64 |

The logical `bool` corresponds to `<stdbool.h>` and occupies exactly one octet. ARM targets supporting these types may use codes 0–2.

### C28x adaptation

Do not record uint8, int8 or bool channels, even by widening them. Convert nonconforming native doubles to eight-byte binary64. Pack names as 20 ASCII octets even if a native `char` is wider. Native `char[20]` memory cannot then be copied directly. Packing directives alone cannot enforce the required representations in headers, entries and arrays.

## Sample arrays

`sample_data1` has type `type1[record_length]`, `sample_data2` has type `type2[record_length]` and so on. Each type comes from the corresponding channel entry.

```text
header
channel_info[0]
channel_info[1]
...
channel_info[channel_num - 1]
sample_data1[record_length]
sample_data2[record_length]
...
sample_dataN[record_length]   // N = channel_num
```

For zero-based channel i, let S[i] be the sample size in bytes from the type table.

```text
channel_info_offset(i) = 50 + 38 * i
sample_data_offset(i)  = 50 + 38 * channel_num
                         + record_length * sum(S[j], 0 <= j < i)
total_bytes           = 50 + 38 * channel_num
                         + record_length * sum(S[i], 0 <= i < channel_num)
```

## Reading the circular buffer

Write all channels at `current_index`, then increment it modulo `record_length`. Always read the entire capacity, starting there and wrapping to slot zero. For `record_length > 0` and `0 <= current_index < record_length`, read oldest to newest as follows.

```text
physical_index(k) = (current_index + k) % record_length
                   // k = 0 .. record_length - 1
latest_index      = (current_index + record_length - 1) % record_length
```

With length 5 and next index 3, read 3, 4, 0, 1, 2. Slot 2 is newest.

Firmware sets capacity at compile time, starts sampling at power-up and maintains both fields. The buffer is normally full before use. Until then, keep initialized zeros before recorded samples. There is no empty-record case, valid-count field or full flag.

Host implementation: [FaultRecord.cs](../UniversalHost/Models/FaultRecord.cs) and [FaultRecordService.cs](../UniversalHost/Services/Communication/FaultRecordService.cs).
