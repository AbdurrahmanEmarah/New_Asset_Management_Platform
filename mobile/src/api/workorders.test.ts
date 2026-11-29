import { localActions, applyChanges } from '@/jobs/workorder';
import { createSender } from '@/offline/send';
import { isTryAgainSoon, RefusedError } from './http';
import { sampleWorkOrders } from './mockWorkOrders';
import { createWorkOrdersApi, type WorkOrderChange } from './workorders';

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

const wo = sampleWorkOrders[1]!;
const summary = (id: string, status: string) => ({ ...wo, id, status });

describe('work orders api', () => {
  it('lists my open jobs through the gateway', async () => {
    const fetchImpl = jest.fn(async () => json(200, { items: [summary('a', 'in_progress'), summary('b', 'completed')], total: 2 }));
    const api = createWorkOrdersApi('http://x', () => 't', fetchImpl);
    expect((await api.listMine('open')).map((w) => w.id)).toEqual(['a']);
    expect((fetchImpl.mock.calls[0] as unknown as [string])[0]).toBe('http://x/api/workorders/workorders?mine=true&pageSize=200');
  });

  it('asks the server for overdue ones', async () => {
    const fetchImpl = jest.fn(async () => json(200, { items: [] }));
    await createWorkOrdersApi('http://x', () => 't', fetchImpl).listMine('overdue');
    expect((fetchImpl.mock.calls[0] as unknown as [string])[0]).toBe('http://x/api/workorders/workorders?mine=true&overdue=true&pageSize=200');
  });

  it.each<[WorkOrderChange, string, string, unknown]>([
    [{ kind: 'wo.start', workOrderId: 'w1', number: 'WO-1' }, 'POST', '/workorders/w1/start', undefined],
    [{ kind: 'wo.hold', workOrderId: 'w1', number: 'WO-1', reason: 'Part' }, 'POST', '/workorders/w1/hold', { reason: 'Part' }],
    [{ kind: 'wo.resume', workOrderId: 'w1', number: 'WO-1' }, 'POST', '/workorders/w1/resume', undefined],
    [{ kind: 'wo.complete', workOrderId: 'w1', number: 'WO-1', note: 'Done' }, 'POST', '/workorders/w1/complete', { note: 'Done' }],
    [{ kind: 'wo.tick', workOrderId: 'w1', number: 'WO-1', itemId: 'c3', done: true, reading: 4.2 }, 'PUT', '/workorders/w1/checklist/c3', { done: true, reading: 4.2 }],
    [{ kind: 'wo.note', workOrderId: 'w1', number: 'WO-1', text: 'Hi' }, 'POST', '/workorders/w1/notes', { text: 'Hi' }],
    [{ kind: 'wo.labour', workOrderId: 'w1', number: 'WO-1', minutes: 30, note: null }, 'POST', '/workorders/w1/labour', { minutes: 30, note: null }],
  ])('sends %j', async (change, method, path, body) => {
    const fetchImpl = jest.fn(async () => json(200, wo));
    await createWorkOrdersApi('http://x', () => 't', fetchImpl).send(change);
    const [url, init] = fetchImpl.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe(`http://x/api/workorders${path}`);
    expect(init.method).toBe(method);
    expect(init.body === undefined ? undefined : JSON.parse(init.body as string)).toEqual(body);
  });

  it('turns a 409 into a conflict with the server’s sentence, for review', async () => {
    const detail = 'Only a job in progress can be put on hold. Someone else changed it to Completed.';
    const send = createSender({ workorders: createWorkOrdersApi('http://x', () => 't', jest.fn(async () => json(409, { detail }))), assets: null });
    expect(await send({ kind: 'wo.hold', workOrderId: 'w1', number: 'WO-1', reason: 'Part' })).toEqual({ status: 'conflict', message: detail });
  });

  it('shows a 400 field error for a checklist step', async () => {
    const errors = { reading: ['Enter the reading in mm/s to tick this step.'] };
    const send = createSender({ workorders: createWorkOrdersApi('http://x', () => 't', jest.fn(async () => json(400, { title: 'One or more validation errors occurred.', errors }))), assets: null });
    expect(await send({ kind: 'wo.tick', workOrderId: 'w1', number: 'WO-1', itemId: 'c3', done: true, reading: null })).toEqual({
      status: 'conflict',
      message: 'Enter the reading in mm/s to tick this step.',
    });
  });

  it('retries the "still being loaded" 409 instead of asking for review', async () => {
    const detail = 'The assets are still being loaded. Try again in a few seconds.';
    expect(isTryAgainSoon(new RefusedError(detail, 409))).toBe(true);
    const send = createSender({ workorders: createWorkOrdersApi('http://x', () => 't', jest.fn(async () => json(409, { detail }))), assets: null });
    await expect(send({ kind: 'wo.start', workOrderId: 'w1', number: 'WO-1' })).rejects.toBeInstanceOf(RefusedError);
  });
});

describe('job rules on the phone', () => {
  it('works out the moves from the status and checklist', () => {
    const reasons = (w: Parameters<typeof localActions>[0]) => Object.fromEntries(localActions(w).map((a) => [a.action, a.cannotReason]));
    expect(reasons({ status: 'assigned', checklist: wo.checklist })).toMatchObject({ start: null, complete: 'Start the job before completing it.' });
    expect(reasons({ status: 'in_progress', checklist: wo.checklist })).toMatchObject({
      start: 'This job is already started.',
      hold: null,
      complete: 'Finish the checklist first: 4 of 4 steps are not done.',
    });
    expect(reasons({ status: 'on_hold', checklist: [] })).toMatchObject({ resume: null, complete: 'Resume the job before completing it.' });
  });

  it('shows changes still waiting on the phone', () => {
    const seen = applyChanges(wo, [
      { kind: 'wo.start', workOrderId: wo.id, number: wo.number },
      { kind: 'wo.tick', workOrderId: wo.id, number: wo.number, itemId: 'c3', done: true, reading: 3.1 },
      { kind: 'wo.labour', workOrderId: wo.id, number: wo.number, minutes: 45, note: null },
      { kind: 'wo.note', workOrderId: 'other', number: 'WO-9', text: 'not mine' },
    ]);
    expect(seen.status).toBe('in_progress');
    expect(seen.checklist.find((s) => s.id === 'c3')).toMatchObject({ done: true, reading: 3.1 });
    expect(seen.labourMinutes).toBe(45);
    expect(seen.notes).toEqual([]);
    expect(wo.status).toBe('assigned'); // not mutated
  });
});
