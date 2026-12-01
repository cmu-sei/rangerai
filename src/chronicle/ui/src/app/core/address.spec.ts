import { apiUrl, appUrl, inAppPath, wsUrl } from './address';

describe('address', () => {
  describe('at the root', () => {
    const base = 'http://localhost:4320/';

    it('puts API calls under /api', () => {
      expect(apiUrl('me', base)).toBe('/api/me');
      expect(apiUrl('/chronicles/x?audience=excon', base)).toBe('/api/chronicles/x?audience=excon');
      expect(appUrl('events/x', base)).toBe('/events/x');
    });

    it('makes WebSocket addresses on the same origin', () => {
      expect(wsUrl('api/chronicles/x/live', base)).toBe('ws://localhost:4320/api/chronicles/x/live');
      expect(wsUrl('api/chronicles/x/live', 'https://range.example.org/')).toBe('wss://range.example.org/api/chronicles/x/live');
    });

    it('gives the path inside the app', () => {
      expect(inAppPath(base, 'http://localhost:4320/events/x?audience=excon')).toBe('/events/x?audience=excon');
      expect(inAppPath(base, 'http://localhost:4320/')).toBe('/');
    });
  });

  describe('under /chronicle/', () => {
    const base = 'https://range.example.org/chronicle/';

    it('puts every address under the prefix', () => {
      expect(apiUrl('me', base)).toBe('/chronicle/api/me');
      expect(apiUrl('auth/login?returnUrl=%2Fevents%2Fx', base)).toBe('/chronicle/api/auth/login?returnUrl=%2Fevents%2Fx');
      expect(appUrl('/events/x', base)).toBe('/chronicle/events/x');
      expect(appUrl('', base)).toBe('/chronicle/');
      expect(wsUrl('api/chronicles/x/live?audience=participant', base)).toBe(
        'wss://range.example.org/chronicle/api/chronicles/x/live?audience=participant'
      );
    });

    it('takes the prefix off the path inside the app', () => {
      expect(inAppPath(base, 'https://range.example.org/chronicle/events/x?audience=excon')).toBe('/events/x?audience=excon');
      expect(inAppPath(base, 'https://range.example.org/chronicle/')).toBe('/');
      expect(inAppPath(base, 'https://range.example.org/chronicle')).toBe('/chronicle');
    });
  });
});
