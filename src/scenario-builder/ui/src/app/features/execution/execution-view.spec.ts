import { FeedItem, TimelineEventView } from '../../core/models/execution.model';
import { clockAt, feedSource, feedText, feedTime, feedTitle, nowIndex, objectiveLabel, resultOf } from './execution-view';

const event = (id: string, offset: string | undefined, extra: Partial<TimelineEventView> = {}): TimelineEventView => ({
  number: 1, id, plannedEventId: id, title: id, offset, to: [], objectiveIds: [], visibility: 'excon',
  assignments: [{ id: `as-ghosts-${id}`, by: 'ghosts', how: 'Send email workflow', state: 'confirmed', standing: 'stated' }], ...extra
});
const milestone = (itemId: string, at: string, extra: Partial<FeedItem> = {}): FeedItem => ({
  sequence: 1, at, kind: 'milestone', op: 'add', itemId, app: 'scenario-builder', actor: 'jordan', via: 'person', visibility: 'participant', ...extra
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

  it('puts the feed’s times on the execution’s clock, leaving out the pauses', () => {
    const feed = [
      milestone('ms-resume-1', '2026-12-07T09:40:00Z'),
      milestone('ms-pause-1', '2026-12-07T09:30:00Z'),
      milestone('ms-start', '2026-12-07T09:00:00Z')
    ];

    expect(clockAt('2026-12-07T09:10:00Z', feed)).toBe(600);
    expect(clockAt('2026-12-07T09:35:00Z', feed)).toBe(1800);
    expect(clockAt('2026-12-07T09:45:30Z', feed)).toBe(2130);
    expect(clockAt('2026-12-07T08:59:00Z', feed)).toBeNull();
    expect(clockAt('2026-12-07T09:10:00Z', [])).toBeNull();
  });

  it('takes a report’s time on the clock from the API, so a long feed without its start still says it', () => {
    const report: FeedItem = { sequence: 300, at: '2026-12-07T10:40:00Z', kind: 'observation', op: 'add', itemId: 'ob-1', visibility: 'participant', clockSeconds: 1200 };

    expect(feedTime(report, [])).toBe('00:20:00');
    expect(feedTime({ ...report, clockSeconds: undefined }, [milestone('ms-start', '2026-12-07T10:30:00Z')])).toBe('00:10:00');
  });

  it('says what each report is and who made it', () => {
    expect(feedTitle(milestone('ms-start', 't'))).toBe('Execution started');
    expect(feedText(milestone('ms-pause-1', 't', { text: 'Paused: lunch' }))).toBe('by jordan: lunch');
    expect(feedSource(milestone('ms-start', 't'))).toBe('Mission Control');
    const delivery: FeedItem = {
      sequence: 4, at: 't', kind: 'injectDelivery', op: 'add', itemId: 'delivery-pe-e5', plannedEventId: 'pe-e5', eventTitle: 'Help desk calls',
      text: 'Delivered to IT operations', app: 'scenario-builder', actor: 'priya', via: 'person', visibility: 'excon'
    };
    expect(feedTitle(delivery)).toBe('Help desk calls');
    expect(feedText(delivery)).toBe('Delivered to IT operations');
    expect(feedSource(delivery)).toBe('Recorded by priya · event pe-e5');
    expect(feedSource({ ...delivery, app: 'ghosts', actor: undefined, via: 'app' })).toBe('GHOSTS · event pe-e5');
    expect(feedTitle({ ...delivery, eventTitle: undefined, kind: 'observation' })).toBe('Observed');
  });
});
