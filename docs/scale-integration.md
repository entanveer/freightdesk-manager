# Weight scales in FreightDesk Online — WebSocket integration guide

How an FDO page lists the weight scales attached to a user's PC and reads live weight from one, through the
FreightDesk Manager agent on `ws://localhost:24444`. This is the same socket and the same message style that
FDO already uses for printers (`loadprinters`, `print`).

All request and reply examples below were captured from a running FreightDesk Manager 2.0.6 agent.

---

## 1. At a glance

| Step | Send (text frame) | Reply `command` | Purpose |
|---|---|---|---|
| 0 (optional) | `{"v":1,"id":"1","type":"hello"}` | `hello.result` (JSON) | Is the new agent installed? Does it support scales? |
| 1 | `scales` | `scales` | List the scales (like `loadprinters`) |
| 2 | `read_weight,<port>,<baud>,<dataBits>,<parity>,<stopBits>` | `read_weight` | Read the current weight from one scale. Repeat it while the user is weighing. |

There is no "subscribe to weight" command. The page **polls** `read_weight` (about 5 times a second) while
the weight field is on screen. The agent answers each poll right away from its cached reading, so a poll
never waits on the scale itself.

---

## 2. Connection basics

- **URL:** `ws://localhost:24444`. Any path works. No subprotocol and no authentication.
- **Requests** are plain text: `command,arg1,arg2,…`, separated by commas with no escaping. It is the same
  string that `ws.send(['read_weight', 'COM5', 9600, 8, 'N', 1])` produces.
- **Every request gets exactly one reply.** There are no request ids. Match a reply to its request by the
  reply's `command` field.
- **Replies arrive in completion order, not send order.** A slow `print` can be answered after later
  `read_weight` replies. You can use one socket for printing and scales.
- **Unsolicited messages:** once a connection has sent `scales`, the agent pushes a fresh `scales` reply
  whenever the list changes (a scale plugged in or removed). Handle `scales` at any time, not only right
  after you ask.
- **Rate limit:** at most **50 frames per second per connection**. Frames over the limit are **dropped
  silently, with no reply**. Polling every 200 ms (5/s) is well inside the limit.
- **Origin check:** off by default. If a customer's IT turns on `enforce` mode, only pages on
  `https://freightdesk.online`, `https://*.freightdesk.online`, the Eniture dev domains and `localhost` can
  connect.

### 2.1 Parsing replies

`read_weight` and `scales` replies (the "v0" commands) are **Python-dict style strings**, not JSON:

```
{'command': 'read_weight', 'data': {'weight': '1240', 'unit': 'lb', 'stable': 'true', 'status': 'stable', 'port': 'COM21'}}
```

The agent escapes every `'` and `"` inside string values, and the `N` of any `None` inside a string, as JSON
`\u00XX` escapes. That makes this two-step conversion safe:

```js
function parseAgentReply(text) {
  if (text.startsWith('{"v"')) return JSON.parse(text);   // v1 replies (hello) are real JSON
  return JSON.parse(
    text.replace(/'/g, '"')              // Python quotes  -> JSON quotes
        .replace(/\bNone\b/g, 'null')    // Python None    -> JSON null
  );
}
```

After parsing:

- `true`/`false` values are **strings** (`'true'`/`'false'`), never booleans.
- An empty value is sent as `None`, which becomes `null` after parsing. The agent never sends an empty
  string `''`.

> FDO's older parsers replace `None` with the string `"None"` instead of `null`. If you reuse one of them,
> compare against `"None"` where this guide says `null`.

---

## 3. Step 0 — detect the agent (optional, recommended)

```
>> {"v":1,"id":"1","type":"hello"}
<< {"v":1,"id":"1","type":"hello.result","ok":true,"payload":{"agent":{"name":"FreightDesk Manager","version":"2.0.6","os":"Microsoft Windows NT 10.0.26300.0"},"protocol":{"selected":1,"supported":[0,1]},"capabilities":["print.pdf","scale.serial","v0.scales","v0.read_weight"],"diagnostics":{"originMode":"log"}}}
```

- If `payload.capabilities` contains `v0.scales` and `v0.read_weight`, the scale commands below are available.
- An older print agent (the Electron/Python "FreightDesk Print Manager") does not understand `hello`. It
  either returns something that does not parse or returns nothing. In that case show something like "Update
  FreightDesk Manager to use a scale". Wrap the parse in `try/catch`, and treat "no `hello.result` within
  2 seconds" as "old agent".
- `payload.agent.version` is useful for support screens.

---

## 4. Step 1 — list the scales (`scales`)

### Request

```
scales
```

### Reply: one or more scales

```
{'command': 'scales', 'data': {'COM21': {'port': 'COM21', 'description': 'FreightDesk Virtual Scale (COM21)', 'type': 'serial', 'default': 'no'}}}
```

After parsing:

```json
{
  "command": "scales",
  "data": {
    "COM21": { "port": "COM21", "description": "FreightDesk Virtual Scale (COM21)", "type": "serial", "default": "no" }
  }
}
```

| Field | Meaning |
|---|---|
| key / `port` | The id to send in `read_weight`, e.g. `COM5`. Always upper case. |
| `description` | Display name from Windows Device Manager, or the name set in the tray app. 1–80 characters, never empty. |
| `type` | Always `serial` for now. |
| `default` | `'yes'` for the scale marked as default in the tray app, otherwise `'no'`. |

**Order matters.** The default scale comes first, then the scales configured in the tray, then auto-detected
ones. Use `Object.values(data)` to keep that order, and pre-select the first entry.

### Reply: no scales

```
{'command': 'scales', 'data': None}
```

`data` is `null` (never `{}`). Show "No scale found" and keep the manual COM-port option described below.

### Which scales appear in the list?

The agent lists a COM port as a scale when any of these is true:

1. The scale was set up in the FreightDesk Manager tray app.
2. **Auto-detected:** the device sends weight on its own (continuous output), and the agent recognised it
   when the port appeared or when the service started. Detection only listens and never writes to the port.
3. A `read_weight` on that port has already returned a real reading. From then on the port is listed until
   the service restarts.
4. The port's Windows name contains "Virtual Scale" (the test port, see §8).

**Important difference from printers:** a scale that only answers when asked (a "polled" scale) does not
stream data, so it is **not auto-detected**, even though it is plugged in. Give the user a way to type or
pick a COM port by hand (for example "COM5") and send `read_weight` to it. Once it returns a reading, it
shows up in `scales` too.

**USB HID scales** (the kind that show up as a "HID-compliant" device, with no COM port) are **not read by
the agent**. `read_weight` with an `HID-…` id returns `SCALE_NOT_FOUND`. They have to be read in the browser
with WebHID, which is outside this guide.

### Hot-plug

After you send `scales` once on a connection, the agent sends a new `scales` reply whenever the list changes.
It checks for new ports every 3 s and waits about 0.5 s before sending. You do not need to poll `scales`.
Just replace your dropdown whenever a `scales` message arrives.

---

## 5. Step 2 — read the weight (`read_weight`)

### Request

```
read_weight,<port>,<baud>,<dataBits>,<parity>,<stopBits>
```

| Field | Allowed values | If empty / missing |
|---|---|---|
| `port` | `COM1`, `COM5`, … (required) | — `BAD_REQUEST` |
| `baud` | `1200`, `2400`, `4800`, `9600`, `14400`, `19200`, `38400`, `57600`, `115200` | `9600` |
| `dataBits` | `7`, `8` | `8` |
| `parity` | `N`, `O`, `E`, `M`, `S` (or `None`, `Odd`, `Even`, `Mark`, `Space`) | `N` |
| `stopBits` | `1`, `1.5`, `2` | `1` |

Examples:

```
read_weight,COM5,9600,8,N,1
read_weight,COM5            <- same as 9600 8N1
read_weight,COM3,2400,7,E,1
```

**Which line settings actually apply:**

- If the scale was set up in the **tray app**, the tray's settings are always used, and the values in your
  frame are ignored. This is the most reliable setup for customers.
- Otherwise, the **first** `read_weight` opens the port with the settings in that frame. While the port is
  open, every request must use the same settings, or it gets `SETTINGS_CONFLICT`.
- The port closes **30 s after the last `read_weight`**, so other software can use the scale. The next
  request opens it again.

### Reply: a reading

```
{'command': 'read_weight', 'data': {'weight': '1240', 'unit': 'lb', 'stable': 'true', 'status': 'stable', 'port': 'COM21'}}
```

| Field | Type after parsing | Meaning |
|---|---|---|
| `weight` | string or `null` | The number with a `.` decimal point and the scale's own precision, e.g. `'12.40'`, `'1240'`, `'-0.20'`. **`null` when the scale is over capacity, faulted, or needs calibration or re-zeroing.** Never capture `null`. |
| `unit` | string | `lb`, `kg` or `oz`. Grams, milligrams and tonnes are converted to `kg`. |
| `stable` | `'true'` / `'false'` | The scale has settled. |
| `status` | string | One of the values in the table below. |
| `port` | string | The port this reading came from. Use it to ignore replies for a scale the user has just switched away from. |

| `status` | `stable` | `weight` | What to show |
|---|---|---|---|
| `stable` | `'true'` | value | The weight. **Capture allowed.** |
| `zero` | `'true'` | `'0.00'` etc. | "0.00 lb", or "Place the item on the scale" |
| `motion` | `'false'` | value | The weight, greyed out or marked "settling…". Do not capture yet. |
| `under_zero` | `'false'` | negative value | "Below zero — re-zero the scale" |
| `over_weight` | `'false'` | `null` | "Over capacity" |
| `fault` | `'false'` | `null` | "Scale error" |
| `requires_calibration` | `'false'` | `null` | "Scale needs calibration" |
| `requires_rezero` | `'false'` | `null` | "Re-zero the scale" |
| `unknown` | `'false'` | value | The weight, unconfirmed. Do not capture. |

**Rule for filling the weight field:** accept the value only when
`data.weight !== null && data.stable === 'true' && data.status === 'stable'`.
Then use `parseFloat(data.weight)` and convert to the shipment's unit if needed (1 kg = 2.20462 lb,
1 lb = 16 oz).

### Reply: an error

```
{'command': 'read_weight', 'data': None, 'error': 'SCALE_TIMEOUT'}
```

`data` is `null` and `error` holds a code:

| `error` | Meaning | What the page should do |
|---|---|---|
| `SCALE_CONNECTING` | The port is opening and there is no reading yet. **This is the normal reply to the first poll.** | Keep polling. Show "Connecting…". |
| `SCALE_TIMEOUT` | No data from the scale for 2 s. | Keep polling. If it lasts longer than ~5 s, show "No data from the scale. Check that it is on, check the cable and the serial settings." |
| `PARSER_MISMATCH` | Data is arriving but cannot be read. This usually means the wrong baud/parity or an unsupported output format. | "Scale not recognised. Check the serial settings, or set the scale up in FreightDesk Manager." |
| `SCALE_BUSY` | Another program has the COM port open. | "The scale is in use by another program." The agent retries on its own; this code repeats for 1–30 s between retries. |
| `SCALE_NOT_FOUND` | No such COM port (unplugged, wrong name, or an `HID-…` id). | Stop polling. "Scale not found." Refresh the list. |
| `SCALE_DISCONNECTED` | The port disappeared while it was open. | "Scale disconnected." Keep polling slowly, or wait for a `scales` push. |
| `SETTINGS_CONFLICT` | The port is already open with different line settings, for example from another FDO tab. | Use the same settings in every tab, or set the scale up in the tray app. Clears 30 s after the other reader stops. |
| `BAD_REQUEST` | Missing port or an invalid baud/data bits/parity/stop bits value. | A bug in the frame you sent. Log it. |
| `INTERNAL` | Agent error. | Show a generic error. The details are in the FreightDesk Manager logs. |

> PR 2335 `scale.js` ignores error replies. New FDO code should show them, as described above. They are the
> main way users find out why no weight appears.

### Polling rules

- Poll every **200–250 ms** while the weight field or modal is visible. Stop when it closes, and stop when
  the tab is hidden (`document.visibilityState === 'hidden'`).
- The agent reads the scale only while polls keep arriving (within 2 s of the last one), and releases the
  port 30 s after the last poll.
- Several tabs can read the same scale at the same time, as long as they use the same line settings.
- There is **no tare/zero command**. Zeroing is done on the scale itself. The "Zero" button in the tray app
  only changes what the tray displays.

---

## 6. Complete example (browser JavaScript)

A small, framework-free client you can adapt in `common_scripts.blade.php` or a new `scale.js`:

```js
const FDM_URL = 'ws://localhost:24444';
const POLL_MS = 200;

function parseAgentReply(text) {
  if (text.startsWith('{"v"')) return JSON.parse(text);
  return JSON.parse(text.replace(/'/g, '"').replace(/\bNone\b/g, 'null'));
}

class FdmScaleClient {
  /**
   * @param {object} h
   * @param {(scales: Array<{port,description,type,default}>) => void} h.onScales
   * @param {(r: {weight:number|null, unit, stable:boolean, status, port, capturable:boolean}) => void} h.onWeight
   * @param {(code: string, port: string) => void} h.onError
   * @param {(agent: object|null) => void} [h.onAgent]   null = old agent / not installed
   */
  constructor(h) {
    this.h = h;
    this.port = null;
    this.line = null;
    this.timer = null;
    this.agent = undefined;
  }

  connect() {
    this.ws = new WebSocket(FDM_URL);
    this.ws.onopen = () => {
      this.ws.send(JSON.stringify({ v: 1, id: 'hello', type: 'hello' }));
      this.ws.send('scales');
      setTimeout(() => { if (this.agent === undefined) { this.agent = null; this.h.onAgent?.(null); } }, 2000);
      if (this.port) this._startTimer();
    };
    this.ws.onmessage = (e) => {
      let msg;
      try { msg = parseAgentReply(e.data); } catch { return; }   // old agent / unexpected frame
      this._handle(msg);
    };
    this.ws.onclose = () => {             // agent stopped, not installed, or restarting
      this._stopTimer();
      setTimeout(() => this.connect(), 3000);
    };
  }

  _handle(msg) {
    if (msg.v === 1) {
      if (msg.type === 'hello.result' && msg.ok) { this.agent = msg.payload.agent; this.h.onAgent?.(msg.payload); }
      return;
    }
    if (msg.command === 'scales') {
      this.h.onScales(msg.data ? Object.values(msg.data) : []);
    } else if (msg.command === 'read_weight') {
      if (!msg.data) { this.h.onError(msg.error || 'INTERNAL', this.port); return; }
      const d = msg.data;
      if (d.port !== this.port) return;   // late reply for a scale the user switched away from
      this.h.onWeight({
        weight: d.weight === null ? null : parseFloat(d.weight),
        unit: d.unit,
        stable: d.stable === 'true',
        status: d.status,
        port: d.port,
        capturable: d.weight !== null && d.stable === 'true' && d.status === 'stable',
      });
    }
  }

  /** Start polling one scale. line = {baud, dataBits, parity, stopBits}; omit to use the tray settings or 9600 8N1. */
  startReading(port, line = null) {
    this.port = port.trim().toUpperCase();
    this.line = line;
    this._startTimer();
  }

  stopReading() {
    this.port = null;
    this._stopTimer();
  }

  _frame() {
    const l = this.line;
    return l
      ? `read_weight,${this.port},${l.baud ?? ''},${l.dataBits ?? ''},${l.parity ?? ''},${l.stopBits ?? ''}`
      : `read_weight,${this.port}`;
  }

  _startTimer() {
    this._stopTimer();
    this.timer = setInterval(() => {
      if (document.visibilityState === 'hidden') return;
      if (this.ws?.readyState === WebSocket.OPEN) this.ws.send(this._frame());
    }, POLL_MS);
  }

  _stopTimer() {
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }
}
```

Usage on a shipment page:

```js
const scale = new FdmScaleClient({
  onAgent: (a) => { if (!a) showNotice('Install or update FreightDesk Manager to use a scale.'); },
  onScales: (list) => {
    fillDropdown('#scale-select', list.map(s => ({ value: s.port, text: s.description })));
    if (list.length && !scale.port) scale.startReading(list[0].port);   // first = default scale
  },
  onWeight: (r) => {
    showLiveWeight(r.weight === null ? '—' : `${r.weight} ${r.unit}`, r.status);
    toggleCaptureButton(r.capturable);
  },
  onError: (code) => showScaleMessage(code),   // table in §5
});
scale.connect();

document.querySelector('#scale-select').addEventListener('change', (e) => scale.startReading(e.target.value));
document.querySelector('#capture-weight').addEventListener('click', () => { /* copy the last capturable weight into the form */ });
```

---

## 7. Suggested UI in FDO

1. **Scale dropdown** filled from `scales`, with the first entry pre-selected. Add an "Other COM port…"
   option with a text box for polled scales that are not auto-detected (§4).
2. **Optional serial settings** (baud, data bits, parity, stop bits) per scale, saved in the user's or
   warehouse's FDO settings. Leave them empty to use the tray settings, or 9600 8N1.
3. **Live weight** display that updates on every reply, with a "settling…" look while `stable` is `'false'`.
4. **"Use weight" button**, or auto-fill, enabled only while the reading is capturable.
5. **Status line** for the error codes in §5, plus an "Install FreightDesk Manager" link when the socket
   cannot connect or `hello` does not answer.

---

## 8. Testing without a real scale

On a developer PC with FreightDesk Manager installed:

1. Install **com0com** and create a virtual port pair, for example COM20 ↔ COM21. Name COM21
   "FreightDesk Virtual Scale (COM21)" and COM20 "FreightDesk Scale Simulator (COM20)". The agent always
   lists the "Virtual Scale" port and hides the "Scale Simulator" port.
2. Run the simulator on COM20:
   ```powershell
   dotnet run --project tools\FreightDesk.ScaleSim -- --port COM20 --protocol fairbanks --curve ltl
   ```
3. From the page, `read_weight,COM21` returns live readings.

To try commands without a browser:

```powershell
dotnet run --project tools\FreightDesk.ProtocolProbe -- scales "read_weight,COM21,9600,8,N,1"
```

Captured with the simulator running:

```
>> scales
<< {'command': 'scales', 'data': {'COM21': {'port': 'COM21', 'description': 'FreightDesk Virtual Scale (COM21)', 'type': 'serial', 'default': 'no'}}}
>> read_weight,COM21,9600,8,N,1
<< {'command': 'read_weight', 'data': {'weight': '1240', 'unit': 'lb', 'stable': 'true', 'status': 'stable', 'port': 'COM21'}}
>> read_weight,COM21,4800,7,E,1          (port already open at 9600 8N1)
<< {'command': 'read_weight', 'data': None, 'error': 'SETTINGS_CONFLICT'}
>> read_weight,COM99,9600,8,N,1
<< {'command': 'read_weight', 'data': None, 'error': 'SCALE_NOT_FOUND'}
>> read_weight
<< {'command': 'read_weight', 'data': None, 'error': 'BAD_REQUEST'}
```

Without the simulator running, `read_weight,COM21` returns `SCALE_TIMEOUT`.

---

## 9. Implementation checklist

- [ ] Connect to `ws://localhost:24444`. Reconnect every few seconds after a close.
- [ ] Send `hello` and detect old or missing agents.
- [ ] Send `scales` once per connection. Handle `scales` replies at any time (hot-plug pushes).
- [ ] Treat `data: None` in `scales` as an empty list. Keep the manual COM-port option.
- [ ] Poll `read_weight` every 200–250 ms only while the weight UI is visible. Stop on close or hidden tab.
- [ ] Ignore `read_weight` replies whose `data.port` is not the selected scale.
- [ ] Capture only when `weight !== null && stable === 'true' && status === 'stable'`.
- [ ] Convert `unit` (`lb`/`kg`/`oz`) to the shipment's unit.
- [ ] Show the error codes from §5 to the user. Treat `SCALE_CONNECTING` and a short `SCALE_TIMEOUT` as normal.
- [ ] Use the same line settings in every tab, or rely on the tray app's settings.
- [ ] Stay under 50 frames per second per connection, including print traffic.

Reference: the full wire contract is in [protocol-v0.md](protocol-v0.md).
