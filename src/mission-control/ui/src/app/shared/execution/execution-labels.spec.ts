import { TimelineEventView } from '../../core/models/execution.model';
// Chronicle's one copy of how offsets read, which every app that reads them runs.
import conformance from '../../../../../../chronicle/schema/offsets.conformance.json';
import { answerText, carrierName, carriers, clockText, elapsedAt, eventsOf, offsetSeconds, offsetText, timelineSummary, wontCarryOut } from './execution-labels';

const event = (id: string, by: string[] = []): TimelineEventView => ({
  number: 1, id, plannedEventId: `pe-${id}`, title: id, to: [], objectiveIds: [], visibility: 'excon',
  assignments: by.map(b => ({ id: `as-${b}-${id}`, by: b, state: 'confirmed', standing: 'stated' }))
});

describe('execution labels', () => {
  it('shows an offset as hours and minutes, with seconds or days only when there are some', () => {
    expect(offsetText('00:05:00')).toBe('00:05');
    expect(offsetText('01:05:30')).toBe('01:05:30');
    expect(offsetText('00:05:30.5000000')).toBe('00:05:30');   // another app's fraction of a second
    expect(offsetText('1.02:00:00')).toBe('1d 02:00');
    expect(offsetText(undefined)).toBe('');
    expect(offsetText('soon')).toBe('soon');
  });

  it('reads an offset in every form the API takes', () => {
    expect(offsetSeconds('00:40')).toBe(2400);
    expect(offsetSeconds('1:05:30')).toBe(3930);
    expect(offsetSeconds('00:05:30.5000000')).toBe(330.5);   // another app's fraction of a second, kept
    expect(offsetSeconds('00:05:59.9')).toBe(359.9);
    expect(offsetSeconds('T+00:10')).toBe(600);
    expect(offsetSeconds('90m')).toBe(5400);
    expect(offsetSeconds('1h30m')).toBe(5400);
    expect(offsetSeconds('1.00:00:00')).toBe(86400);
    expect(offsetSeconds(offsetText('1.02:00:00'))).toBe(93600);   // as a day's offset is shown, so it can be edited and saved
    expect(offsetSeconds('')).toBeNull();
    expect(offsetSeconds('later')).toBeNull();
  });

  it('reads every offset of Chronicle’s conformance file as exactly its seconds', () => {
    expect(conformance.accepted.length).toBeGreaterThan(0);
    for (const { offset, seconds } of conformance.accepted) {
      expect(offsetSeconds(offset), offset).toBe(seconds);
    }
  });

  it('refuses every offset Chronicle’s conformance file refuses, and never reads one as zero', () => {
    expect(conformance.refused.length).toBeGreaterThan(0);
    for (const offset of conformance.refused) {
      // T+5m is refused as an offset in a record. Typed by a person it is five minutes, as the API takes it; never zero,
      // and never a negative one.
      const read = offsetSeconds(offset);
      if (read !== null) {
        expect(offset.startsWith('-'), offset).toBe(false);
        expect(read, offset).toBeGreaterThan(0);
      }
    }
    expect(conformance.refused.filter(o => offsetSeconds(o) !== null)).toEqual(['T+5m']);
  });

  it('counts a running clock on from when it was read, and holds a paused one', () => {
    const running = { clock: { state: 'running', elapsedSeconds: 60, pauses: 0 } } as never;
    const paused = { clock: { state: 'paused', elapsedSeconds: 60, pauses: 1 } } as never;
    expect(clockText(elapsedAt(running, 1_000, 31_000))).toBe('00:01:30');
    expect(clockText(elapsedAt(paused, 1_000, 31_000))).toBe('00:01:00');
    expect(clockText(4360)).toBe('01:12:40');
  });

  it('names who carries an event out, and counts them, nobody last', () => {
    expect(carrierName('ghosts')).toBe('GHOSTS');
    expect(carrierName('ghosts', true)).toBe('GHOSTS simulated users');
    expect(carrierName('excon')).toBe('Exercise control');
    expect(carrierName('pandora')).toBe('Pandora');
    expect(carriers([event('a', ['ghosts']), event('b', ['ghosts', 'excon']), event('c')])).toEqual([
      { by: 'ghosts', count: 2 }, { by: 'excon', count: 1 }, { by: '', count: 1 }
    ]);
  });

  it('reads a timeline answer in either form, and shows one as text', () => {
    expect(eventsOf(['Kickoff', { id: 'E2', title: 'Phish', offset: '00:10:00' }])).toEqual([
      { title: 'Kickoff' }, { id: 'E2', title: 'Phish', offset: '00:10:00' }
    ]);
    expect(answerText([{ id: 'E1', title: 'Kickoff' }, 'Phish'])).toBe('Kickoff; Phish');
    expect(answerText(null)).toBe('—');
  });

  it('reads needs approval with nothing drafted as the app saying it won’t carry the event out', () => {
    expect(wontCarryOut({ state: 'needsApproval' })).toBe(true);
    expect(wontCarryOut({ state: 'needsApproval', reference: 'draft-1' })).toBe(false);
    expect(wontCarryOut({ state: 'proposed' })).toBe(false);
    expect(wontCarryOut({ state: 'confirmed' })).toBe(false);
  });

  it('sums a timeline up', () => {
    expect(timelineSummary([])).toBe('No events yet');
    expect(timelineSummary([{ name: 'Break-in', events: [event('a'), event('b')] }, { name: 'Spread', events: [event('c')] }])).toBe('3 events in 2 phases');
    expect(timelineSummary([{ events: [event('a')] }])).toBe('1 event');
  });
});
