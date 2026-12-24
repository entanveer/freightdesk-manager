# FreightDesk Manager — legacy protocol v0 (frozen)

This is the wire contract between FreightDesk Online pages and the agent on `ws://localhost:24444`. It is byte-compatible with what `common_scripts.blade.php`, the settings and demo pages, and PR 2335 `scale.js` (pinned at commit `1ee67f7f7`) send and parse. **It does not change.** New features go into v1 (plan §4.3).

## Transport

- WebSocket text frames on `localhost:24444`, on both `127.0.0.1` and `[::1]`. Any path is accepted. No subprotocol, and no authentication. The `Origin` check is optional and off by default (`originMode: log`).
- A request is `command[,arg1[,arg2…]]`, split on `,` with no escaping. It is exactly what `WebSocket.send(array)` produces.
- Every frame gets exactly one reply. Unknown, empty or malformed frames never close the connection.
- Replies arrive in completion order, so a slow `print` is overtaken by later `read_weight` replies. FDO matches replies by `command`.
- The only unsolicited frame is the `scales` reply. It is pushed on hot-plug, and only to connections that have sent `scales`.
- `GET /` returns `200 FreightDesk Manager active`.

## Requests and replies

| Request | Reply |
|---|---|
| `loadprinters` | `{'command': 'loadprinters', 'data': {'<name>': '<name>', …}}` |
| `print,<printer>,<paper>,<url1::url2…>,<labelType>` | `{'command': 'print', 'data': 'File Successfully Printed'}` once printed, or `{'command': 'print', 'data': 'print command executed'}` on any failure |
| `stock,<printer>` | `{'command': 'stock', 'data': ['Letter', …]}`, or `data: None` for an unknown printer |
| `scales` | `{'command': 'scales', 'data': {'COM5': {'port': 'COM5', 'description': '…', 'type': 'serial', 'default': 'yes'}, …}}`, or `{'command': 'scales', 'data': None}` when there are no scales (never `{}`) |
| `read_weight,<port>,<baud>,<dataBits>,<parity>,<stopBits>` | `{'command': 'read_weight', 'data': {'weight': '12.40', 'unit': 'lb', 'stable': 'true', 'status': 'stable', 'port': 'COM5'}}`, or `{'command': 'read_weight', 'data': None, 'error': '<CODE>'}` |
| anything else (`Initialize`, `FirstInitialize`, empty, …) | `{'command': '<command>', 'data': None}` |
| internal error | `{'command': 'page'}` (`read_weight` instead gets `error: 'INTERNAL'`) |

### `print`

- `paper` is `4x6`, `8x11` or `A4`. An empty value means the printer default.
- The paper is applied only when the printer's driver lists it. FDO's `printWithFDPM` always sends `A4`, and the agent does not force that onto a label printer.
- Several URLs separated by `::` print as one job. FDO sends copies as repeated frames, and each frame is one job.
- URLs must be `https`, on a host in `download.allowedHosts` (default: `freightdesk.online`, `www.freightdesk.online`). Redirects are re-checked against the same list.

### `read_weight`

- `parity` is `N`/`O`/`E`/`M`/`S` (or the words), or the literal `None` that scale.js sends when no serial settings are saved. Missing line fields default to 9600 8N1.
- `weight` is a string with a `.` decimal point and the device's precision. It is the bare `None` when the scale reports over capacity, a fault, or needs calibration or re-zeroing, so the page can never capture those values.
- `unit` is always `lb`, `kg` or `oz`. Grams, milligrams and tonnes are converted to kg.
- `stable` is the string `'true'` or `'false'`, never `True`/`False`.
- `status` is one of `stable`, `motion`, `zero`, `under_zero`, `over_weight`, `fault`, `requires_calibration`, `requires_rezero`, `unknown`.
- The error codes are below. scale.js ignores error replies.

| Code | Meaning |
|---|---|
| `BAD_REQUEST` | Missing port, or invalid line settings |
| `SCALE_NOT_FOUND` | No such COM port. This includes `HID-…` ids: v1 does not read HID |
| `SCALE_BUSY` | Another program holds the port |
| `SCALE_CONNECTING` | The port is opening; no reading yet |
| `SCALE_TIMEOUT` | The latest reading is older than 2 s |
| `PARSER_MISMATCH` | Data arrives, but no protocol can read it |
| `SCALE_DISCONNECTED` | The port went away while open |
| `SETTINGS_CONFLICT` | The port is already open with other line settings |
| `INTERNAL` | Agent error |

## Encoding

Replies are Python-dict-like strings. FDO turns them into JSON by replacing `'` with `"`, `""` with `"`, and `None` with `"None"` (scale.js matches whole words; the settings and demo pages replace substrings, and the demo page also deletes `False`). Every reply must survive all three variants:

- Strings are single-quoted. A backslash becomes `\\`.
- These characters become JSON unicode escapes, which no rewrite touches: `'` (U+0027), `"` (U+0022), control characters (U+00XX), and the first letter of `None` and `False` inside strings (U+004E, U+0046).
- An empty string is emitted as `None`, because `''` would collapse to a lone quote.
- Python booleans are never sent where FDO parses.

The unit tests port all three FDO parsers and run them on every reply (`tests/FreightDesk.Manager.Core.Tests/FdoParsers.cs`).
