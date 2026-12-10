import { authorLabel, authorTitle } from './item-view';

describe('where an entry came from', () => {
  it('names the app, not its key, and says when an agent wrote it', () => {
    expect(authorLabel({ app: 'mission-control', via: 'person' })).toBe('Mission Control');
    expect(authorLabel({ app: 'ghosts-npc', via: 'agent' })).toBe('GHOSTS · agent');
    expect(authorLabel({ app: 'range-clock', via: 'app' })).toBe('range-clock');
  });

  it('says in full who is behind it, and the name the app gave when it is not the app\'s own', () => {
    expect(authorTitle({ app: 'grayspace', via: 'app' })).toBe('Written by GraySpace');
    expect(authorTitle({ app: 'mission-control', actor: 'lee@example.org', via: 'person' })).toBe('Written by lee@example.org in Mission Control');
    expect(authorTitle({ app: 'mission-control', actor: 'scenario-writer', via: 'agent' })).toBe('Written by the agent scenario-writer in Mission Control');
    expect(authorTitle({ app: 'ghosts-npc', via: 'agent' })).toBe('Written by an agent in GHOSTS (ghosts-npc)');
    expect(authorTitle({ app: 'range-clock', via: 'app' })).toBe('Written by range-clock');
  });
});
