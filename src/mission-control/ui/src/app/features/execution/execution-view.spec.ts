import { FeedItem, TimelineEventView } from '../../core/models/execution.model';
import { feedSource, feedText, feedTime, feedTitle, nowIndex, objectiveLabel, resultOf } from './execution-view';

const event = (id: string, offset: string | undefined, extra: Partial<TimelineEventView> = {}): TimelineEventView => ({
  number: 1, id, plannedEventId: id, title: id, offset, to: [], objectiveIds: [], visibility: 'excon',
  assignments: [{ id: `as-ghosts-${id}`, by: 'ghosts', how: 'Send email workflow', state: 'confirmed', standing: 'stated' }], ...extra
});
const milestone = (itemId: string, at: string, extra: Partial<FeedItem> = {}): FeedItem => ({
  sequence: 1, at, kind: 'milestone', op: 'add', itemId, app: 'mission-control', actor: 'jordan', via: 'person', visibility: 'participant', ...extra
});

describe('execution view', () => {
  it('names the record’s objectives as the scenario does', () => {
    expect(objectiveLabel('obj-o1')).toBe('O1');
    expect(objectiveLabel('O2')).toBe('O2');
  });

  it('says what each event’s result is: done, up next, due now, waiting, needs someone, or not confirmed', () => {
    const done = event('pe-1', '00:05:00', { happened: true, results: [{ id: 'r', kind: 'injectDelivery', text: 'Delivered to 4 of 4 mailboxes' }] });
    expect(resultOf(done, null, 600)).toEqual({ label: 'Done', tone: 'ok', detail: 'Delivered to 4 of 4 mailboxes' });
    expect(resultOf(event('pe-2', '00:50:00'), 'pe-2', 600)).toEqual({ label: 'Up next', tone: 'info', detail: 'Send email workflow' });
    expect(resultOf(event('pe-2', '00:05:00'), 'pe-2', 600).label).toBe('Due now');
    expect(resultOf(event('pe-3', '01:00:00'), 'pe-2', 600).label).toBe('Waiting');
    expect(resultOf(event('pe-3', '01:00:00'), 'pe-2', null).label).toBe('Waiting');
    expect(resultOf(event('pe-4', '01:00:00', { assignments: [] }), null, 600)).toEqual({ label: 'Needs someone', tone: 'warn', detail: 'Nobody carries it out; do it by hand' });
    expect(resultOf(event('pe-4', '00:01:00', { assignments: [] }), null, 600).label).toBe('Due, needs someone');
    const proposed = event('pe-5', '01:00:00', { assignments: [{ id: 'a', by: 'ghosts', how: 'Chat workflow', state: 'proposed', standing: 'proposed' }] });
    expect(resultOf(proposed, null, 600)).toEqual({ label: 'Not confirmed', tone: 'agent', detail: 'Chat workflow' });
    const refused = event('pe-7', undefined, { assignments: [{ id: 'c', by: 'ghosts', how: 'Not scheduled: this event has no time.', state: 'needsApproval', standing: 'stated' }] });
    expect(resultOf(refused, null, 600)).toEqual({ label: 'Not scheduled', tone: 'warn', detail: 'Not scheduled: this event has no time.' });
    // Something drafted (it has a reference) waits for approval: not confirmed, as before.
    expect(resultOf({ ...refused, assignments: [{ ...refused.assignments[0], reference: 'draft-1' }] }, null, 600).label).toBe('Not confirmed');
    const excon = event('pe-6', '01:00:00', { assignments: [{ id: 'b', by: 'excon', state: 'confirmed', standing: 'stated' }] });
    expect(resultOf(excon, null, 600).detail).toBe('Delivered by a person');
  });

  it('puts the now line before the first event due after the clock, and not at all before the start or after the end', () => {
    const events = [event('a', '00:05:00'), event('b', '00:20:00'), event('c', undefined)];
    const running = { state: 'running' as const, elapsedSeconds: 0, pauses: 0 };

    expect(nowIndex(events, running, 600)).toBe(1);
    expect(nowIndex(events, running, 60)).toBe(0);
    expect(nowIndex(events, running, 3600)).toBe(2);
    expect(nowIndex(events.slice(0, 2), running, 3600)).toBe(2);
    expect(nowIndex(events, { ...running, state: 'notStarted' }, 600)).toBe(-1);
    expect(nowIndex(events, { ...running, state: 'ended' }, 600)).toBe(-1);
  });

  it('shows a report’s time on the execution’s clock as the API says it, and the time of day before the start', () => {
    const report: FeedItem = { sequence: 300, at: '2026-12-07T10:40:00Z', kind: 'observation', op: 'add', itemId: 'ob-1', visibility: 'participant', clockSeconds: 1200 };

    expect(feedTime(report)).toBe('00:20:00');
    expect(feedTime({ ...report, clockSeconds: undefined })).toBe(new Date(report.at!).toTimeString().slice(0, 8));
  });

  it('says what each report is and who made it', () => {
    expect(feedTitle(milestone('ms-start', 't'))).toBe('Execution started');
    expect(feedText(milestone('ms-pause-1', 't', { text: 'Paused: lunch' }))).toBe('by jordan: lunch');
    expect(feedSource(milestone('ms-start', 't'))).toBe('Mission Control');
    const delivery: FeedItem = {
      sequence: 4, at: 't', kind: 'injectDelivery', op: 'add', itemId: 'delivery-pe-e5', plannedEventId: 'pe-e5', eventTitle: 'Help desk calls',
      text: 'Delivered to IT operations', app: 'mission-control', actor: 'priya', via: 'person', visibility: 'excon'
    };
    expect(feedTitle(delivery)).toBe('Help desk calls');
    expect(feedText(delivery)).toBe('Delivered to IT operations');
    expect(feedSource(delivery)).toBe('Recorded by priya · event pe-e5');
    expect(feedSource({ ...delivery, app: 'ghosts', actor: undefined, via: 'app' })).toBe('GHOSTS · event pe-e5');
    expect(feedTitle({ ...delivery, eventTitle: undefined, kind: 'observation' })).toBe('Observed');
  });
});
