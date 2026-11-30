import { applyPartChanges, lineChangeReason } from '@/jobs/parts';
import { createSender } from '@/offline/send';
import { createInventoryApi, formatQuantity, parseQuantity, type PartChange, type PartLine } from './inventory';

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

const part = { id: 'p1', number: 'PRT-1', name: 'Belt', unit: 'each' };
const store = { id: 's1', name: 'Main store', siteId: 'site' };

describe('quantities', () => {
  it('counts "each" in whole numbers', () => {
    expect(parseQuantity('2', 'each')).toEqual({ value: 2 });
    expect(parseQuantity('2.5', 'each')).toEqual({ problem: 'Use a whole number, like 2.' });
    expect(parseQuantity('3', 'pcs')).toEqual({ value: 3 });
  });

  it('allows up to 3 decimals for other units, with a comma too', () => {
    expect(parseQuantity('8,4', 'kg')).toEqual({ value: 8.4 });
    expect(parseQuantity('1.125', 'm')).toEqual({ value: 1.125 });
    expect(parseQuantity('1.1255', 'm')).toEqual({ problem: 'Use a number with up to 3 decimals, like 1.25 m.' });
    expect(parseQuantity('', 'm')).toEqual({ problem: 'Enter a quantity.' });
    expect(formatQuantity(8.4, 'kg')).toBe('8.4 kg');
    expect(formatQuantity(2, 'each')).toBe('2 each');
  });
});

describe('inventory api', () => {
  it('reads stock at the job’s site', async () => {
    const fetchImpl = jest.fn(async () => json(200, []));
    await createInventoryApi('http://x', () => 't', fetchImpl).stock('p1', 'site 1');
    expect((fetchImpl.mock.calls[0] as unknown as [string])[0]).toBe('http://x/api/inventory/stock?partId=p1&siteId=site%201');
  });

  it.each<[PartChange, string, string, unknown]>([
    [{ kind: 'part.plan', workOrderId: 'w1', number: 'WO-1', localId: 'local-1', part, store, quantity: 2 }, 'POST', '/work-orders/w1/parts', { partId: 'p1', storeId: 's1', quantity: 2 }],
    [{ kind: 'part.use', workOrderId: 'w1', number: 'WO-1', lineId: 'l1', partNumber: 'PRT-1', usedQuantity: 0 }, 'PUT', '/work-orders/w1/parts/l1', { usedQuantity: 0 }],
    [{ kind: 'part.remove', workOrderId: 'w1', number: 'WO-1', lineId: 'l1', partNumber: 'PRT-1' }, 'DELETE', '/work-orders/w1/parts/l1', undefined],
  ])('sends %j', async (change, method, path, body) => {
    const fetchImpl = jest.fn(async () => json(200, { lines: [] }));
    await createInventoryApi('http://x', () => 't', fetchImpl).send(change);
    const [url, init] = fetchImpl.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe(`http://x/api/inventory${path}`);
    expect(init.method).toBe(method);
    expect(init.body === undefined ? undefined : JSON.parse(init.body as string)).toEqual(body);
  });

  it('turns "Only X are free" (409) into a conflict for review', async () => {
    const detail = 'Only 6 each Fan motor mount kit are free in Main store (4 reserved for other work). Plan less, choose another store, or receive more first.';
    const inventory = createInventoryApi('http://x', () => 't', jest.fn(async () => json(409, { detail })));
    const send = createSender({ workorders: null, assets: null, inventory });
    expect(await send({ kind: 'part.plan', workOrderId: 'w1', number: 'WO-1', localId: 'l', part, store, quantity: 10 })).toEqual({
      status: 'conflict',
      message: detail,
    });
  });
});

describe('part lines on the phone', () => {
  const line: PartLine = {
    id: 'l1',
    workOrderId: 'w1',
    part,
    store,
    planned: 2,
    used: null,
    state: 'planned',
    issued: 0,
    addedByName: 'Sam',
    addedAt: '',
    cannotChangeReason: null,
  };

  it('shows waiting plans, used quantities and removals', () => {
    const shown = applyPartChanges('w1', [line, { ...line, id: 'l2' }], [
      { kind: 'part.plan', workOrderId: 'w1', number: 'WO-1', localId: 'local-9', part, store, quantity: 1 },
      { kind: 'part.use', workOrderId: 'w1', number: 'WO-1', lineId: 'l1', partNumber: 'PRT-1', usedQuantity: 0 },
      { kind: 'part.remove', workOrderId: 'w1', number: 'WO-1', lineId: 'l2', partNumber: 'PRT-1' },
      { kind: 'part.remove', workOrderId: 'other', number: 'WO-2', lineId: 'l1', partNumber: 'PRT-1' },
    ]);
    expect(shown.map((l) => [l.id, l.state, l.used, l.local])).toEqual([
      ['l1', 'released', 0, false],
      ['local-9', 'planned', null, true],
    ]);
    expect(lineChangeReason(shown[1]!)).toMatch(/saved on this phone/);
    expect(lineChangeReason({ ...line, local: false, cannotChangeReason: 'The job is completed.' })).toBe('The job is completed.');
  });
});
