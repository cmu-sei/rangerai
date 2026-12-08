import { apiUrl, appRoot, appUrl, inAppPath, wsUrl } from './address';

describe('addresses', () => {
  describe.each([
    ['http://localhost/', ''],
    ['http://localhost/scenario-builder/', '/scenario-builder']
  ])('with <base href> %s', (base, prefix) => {
    it('puts the path under the base', () => {
      expect(appUrl('scenarios/3?stage=2', base)).toBe(`${prefix}/scenarios/3?stage=2`);
      expect(appUrl('/login', base)).toBe(`${prefix}/login`);
    });

    it('puts API calls under the base', () => {
      expect(apiUrl('me', base)).toBe(`${prefix}/api/me`);
      expect(apiUrl('/auth/login?returnUrl=%2F', base)).toBe(`${prefix}/api/auth/login?returnUrl=%2F`);
      expect(apiUrl('', base)).toBe(`${prefix}/api/`);
    });

    it('makes WebSocket addresses, and the root the agent calls', () => {
      expect(wsUrl('api/live', base)).toBe(`ws://localhost${prefix}/api/live`);
      expect(wsUrl('api/live', base.replace('http:', 'https:'))).toBe(`wss://localhost${prefix}/api/live`);
      expect(appRoot(base)).toBe(`http://localhost${prefix}`);
    });

    it('takes the base off where the person is', () => {
      expect(inAppPath(`http://localhost${prefix}/scenarios/3?stage=2`, base)).toBe('/scenarios/3?stage=2');
      expect(inAppPath(`http://localhost${prefix}/`, base)).toBe('/');
    });
  });

  it('uses the document base by default', () => {
    expect(apiUrl('me')).toBe(new URL('api/me', document.baseURI).pathname);
  });
});
