// Talks to the installed app the way a FreightDesk Online page does, on a real Mac with a real print queue.
import net from 'node:net';

const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const received = [];
net.createServer((s) => { s.on('data', (d) => received.push(d)); s.on('error', () => {}); }).listen(9100, '127.0.0.1');

async function connect(port) {
  const ws = new WebSocket(`ws://localhost:${port}`);
  await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = () => reject(new Error(`cannot connect to ${port}`)); });
  const ask = (text) => new Promise((resolve, reject) => {
    const command = text.split(',')[0];
    const timer = setTimeout(() => reject(new Error(`No reply to ${text}`)), 60000);
    ws.onmessage = ({ data }) => {
      if (!text.startsWith('{') && !data.includes(`'command': '${command}'`)) return; // a pushed scale list
      clearTimeout(timer);
      console.log(`>> ${text}\n<< ${data}`);
      resolve(data);
    };
    ws.send(text);
  });
  return {
    ask,
    expect: async (text, pattern) => {
      const reply = await ask(text);
      if (!pattern.test(reply)) throw new Error(`Unexpected reply to ${text}: ${reply}`);
    },
  };
}

const app = await connect(24444);
await wait(11000); // the printer list is kept for ten seconds
await app.expect('loadprinters', /'Test Label Printer': 'Test Label Printer'/);
await app.expect('{"v":1,"id":"1","type":"hello"}', /"ok":true/);
await app.expect('stock,Test Label Printer', /Letter/);
await app.expect('scales', /'command': 'scales'/);
await app.expect('read_weight,COM99,9600,8,N,1', /SCALE_NOT_FOUND/);
await app.expect('print,Test Label Printer,4x6,https://example.com/a.pdf,parcel_label', /print command executed/);

const test = await connect(24555);
const pdf = 'https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf';
for (const [paper, type] of [['4x6', 'parcel_label'], ['8x11', 'parcel_label'], ['A4', 'ltl_labels']]) {
  const before = Buffer.concat(received).length;
  await test.expect(`print,Test Label Printer,${paper},${pdf},${type}`, /File Successfully Printed/);
  for (let i = 0; i < 60 && Buffer.concat(received).length - before < 500; i++) await wait(500);
  const bytes = Buffer.concat(received).length - before;
  console.log(`${paper} ${type}: the printer received ${bytes} bytes`);
  if (bytes < 500) throw new Error('Nothing reached the printer.');
}

let weight = '';
for (let i = 0; i < 60 && !/'weight': '12.40'.*'stable': 'true'/.test(weight); i++) {
  await wait(500);
  weight = await test.ask('read_weight,COM3,9600,8,N,1');
}
if (!/'weight': '12.40', 'unit': 'lb', 'stable': 'true'/.test(weight)) throw new Error(`The simulated scale was not read: ${weight}`);
await test.expect('scales', /'COM3': \{'port': 'COM3', 'description': 'Test scale \(COM3\)'/);
process.exit(0);
