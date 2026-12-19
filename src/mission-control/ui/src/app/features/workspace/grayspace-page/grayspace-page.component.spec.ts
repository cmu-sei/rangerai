import { signal, WritableSignal } from '@angular/core';
import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, Subject, of, throwError } from 'rxjs';
import { AnsweredView, Me, ScenarioType, ScenarioTypeQuestion } from '../../../core/models/builder.model';
import { BaseJobView, DeployAnswer, GraySpaceCall, EnclaveView, FollowView, GraySpaceOffers, GraySpaceStatus, EnclaveSpec, ReviewView } from '../../../core/models/grayspace.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { MeService } from '../../../core/services/me.service';
import { WorkspaceStore } from '../workspace.store';
import { GraySpacePageComponent } from './grayspace-page.component';

const question = (id: string, label: string): ScenarioTypeQuestion => ({ id, label, text: `${label}?`, why: 'w', answer: 'list', path: `/network/${id}` });

const scenarioType: ScenarioType = {
  id: 'small-unit-team-exercise', version: '1', name: 'Small Unit Team Exercise', drafts: [], topology: true,
  stages: [{ number: 0, title: 'Network and Range', questions: [question('segments', 'Network Segments'), question('connectivity', 'Connectivity')] }]
};

const answered: AnsweredView = {
  id: 'segments', stage: 0, value: ['IT Network: Corporate services', 'DMZ: Jump hosts'], who: 'stated', by: 'dev', via: 'person', time: '2026-11-02T00:00:00Z'
};

const newSpec = (): EnclaveSpec => ({ apiVersion: 'grayspace/v1', kind: 'Enclave', slug: 'cyber-antigen', prefix: 'cyberant', owner: 'mission-control', sites: [], hosts: [], role_vars: {} });

const offers: GraySpaceOffers = {
  server: {
    jobs: true, core_jobs: true, enclave_features: ['nat-site', 'internet-host'], management_subnet: '10.0.0.0/16', enclave_pool: '192.168.0.0/16',
    images: [{ name: 'ubuntu-24.04-vm', type: 'vm', os_family: 'ubuntu', description: 'Ubuntu 24.04', cores: 2, memory: 2048, disk: 20 }],
    roles: [
      { name: 'web', description: 'nginx', os_families: ['ubuntu'] },
      {
        name: 'ghosts-client', description: 'A GHOSTS client', os_families: ['ubuntu', 'windows'],
        variables: { client_url: { description: 'Where the client archive is', required: true }, api_url: { description: 'The GHOSTS API', required: true } }
      }
    ],
    capacity: null
  },
  capabilities: {
    dns: { tlds: ['com'], hosting: [{ hostname: 'dns-cloudflare' }], resolvers: [{ hostname: 'dns-resolver-chi' }] },
    cas: [{ hostname: 'ca-graytrust', name: 'GrayTrust' }],
    isps: [{ name: 'Lumen', asn: 3356, locations: ['Chicago'] }]
  },
  core: { version: { name: 'grayspace/2026.10', scope: 'tier1' }, status: 'healthy', routers: { expected: 3, running: 3 }, bgp: { total: 4, established: 4 } },
  map: { features: [{ id: 'lum-chi:are-ash', properties: { kind: 'link', type: 'PEERS_WITH', state: 'up' } }] },
  enclaves: [],
  problems: { attachmentPoints: 'GraySpace refused it: Not Found' }
};

const failedJob: FollowView = {
  enclave: { spec: newSpec(), version: 'sha256:abcdef0123456789', instanceId: 'cyberant', jobId: 'job-1' },
  instance: { id: 'cyberant', state: 'failed' },
  job: { id: 'job-1', kind: 'create', state: 'failed', stage: 'apply', finished: '2026-11-06T10:00:00Z', error: 'terraform apply failed' },
  log: 'validate ok\napply failed\n'
};

async function render(
  status: GraySpaceStatus | null = { connected: true, answering: true, url: 'http://gs.local:8000', connectedBy: 'dev', since: '2026-11-06T09:00:00Z' },
  me: Me = { user: 'dev', admin: true },
  shown: GraySpaceOffers = offers,
  drafted: EnclaveSpec | null = null,
  rights: { edit: boolean; deploy: boolean } = { edit: true, deploy: true },
  review: ReviewView = { state: 'on', deployment: 's4o0', shared: false }
) {
  let enclave: EnclaveView = { spec: newSpec() };
  const api = {
    getGraySpace: vi.fn((): Observable<GraySpaceStatus> => status ? of(status) : NEVER),
    connectGraySpace: vi.fn((url: string): Observable<GraySpaceStatus> => of({ connected: true, answering: true, url, connectedBy: 'dev', since: '2026-11-06T09:00:00Z' })),
    disconnectGraySpace: vi.fn(() => of(undefined)),
    getGraySpaceOffers: vi.fn(() => of(shown)),
    getEnclave: vi.fn(() => of(enclave)),
    putEnclave: vi.fn((_: number, spec: EnclaveSpec) => of(enclave = { ...enclave, spec })),
    reuseEnclave: vi.fn(),
    draftEnclave: vi.fn((): Observable<EnclaveView> => drafted ? of(enclave = { ...enclave, spec: drafted }) : throwError(() => new HttpErrorResponse({ status: 422 }))),
    validateEnclave: vi.fn(() => of({
      enclave, graySpace: { valid: false, version: 'sha256:aa', findings: [{ code: 'NO_SITES', severity: 'warning', path: 'sites', message: 'The enclave has no sites' }] }
    })),
    deployEverything: vi.fn((): Observable<DeployAnswer> => of({
      enclave: { ...enclave, instanceId: 'cyberant', jobId: 'job-r1' }, graySpace: { job: { id: 'job-r1', kind: 'rollout', state: 'queued' } }
    })),
    getReview: vi.fn((): Observable<ReviewView> => of(review)),
    setReview: vi.fn((_id: number, deployed: boolean): Observable<ReviewView> =>
      of(review = deployed ? { state: 'on', deployment: 's9zz', shared: false } : { state: 'off', shared: false })),
    getPlayerView: vi.fn(() => of({ enabled: true })),
    getGraySpaceCalls: vi.fn((): Observable<GraySpaceCall[]> => of([
      { id: 2, at: '2026-12-11T22:39:45Z', method: 'POST', url: 'http://gs.local:8000/deployments/s4o0/api/v1/deploy', deployment: 's4o0', scenario: 7, status: 409,
        milliseconds: 12, response: '{"detail":"Job job-r1 (rollout) is running"}' },
      { id: 1, at: '2026-12-11T22:39:44Z', method: 'PUT', url: 'http://gs.local:8000/deployments/s4o0/api/v1/draft', deployment: 's4o0', scenario: 7, status: 200,
        milliseconds: 30, request: '{"enclaves":[{"slug":"cyber-antigen","prefix":"cyberant"}]}' }
    ])),
    setPlayerView: vi.fn((_id: number, enabled: boolean) => of({ enabled })),
    saveEnclave: vi.fn(() => of({ enclave: { ...enclave, version: 'sha256:abcdef0123456789' }, graySpace: { slug: 'cyber-antigen', version: 'sha256:abcdef0123456789', created: true, findings: [] } })),
    planEnclave: vi.fn(),
    createInstance: vi.fn(() => of({ enclave: failedJob.enclave, graySpace: { instance: 'cyberant', job: { id: 'job-1' } } })),
    followEnclave: vi.fn(() => of<FollowView>({ enclave })),
    destroyInstance: vi.fn(),
    jobAction: vi.fn(),
    getBasePreflight: vi.fn(() => of({ ready: true, version: 'grayspace/2026.11', scope: 'tier1', checks: [{ name: 'proxmox-api', status: 'ok', message: 'Proxmox answers' }] })),
    baseAction: vi.fn(() => of({ job: { id: 'job-b1' } })),
    destroyBase: vi.fn(() => of([])),
    followBase: vi.fn((): Observable<BaseJobView> => of({})),
    baseJobAction: vi.fn(() => of({}))
  };
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: BuilderApiService, useValue: api },
      { provide: MeService, useValue: { me: signal(me) } },
      {
        provide: WorkspaceStore,
        useValue: {
          scenarioId: signal(7), scenarioType: signal(scenarioType), name: signal('Cyber Antigen'), answer: (id: string) => id === 'segments' ? answered : undefined,
          canEdit: signal(rights.edit), canDeploy: signal(rights.deploy), canOwn: signal(rights.edit)
        }
      }
    ]
  });
  const fixture = TestBed.createComponent(GraySpacePageComponent);
  await fixture.whenStable();
  return { fixture, api, root: fixture.nativeElement as HTMLElement };
}

const section = (root: HTMLElement, title: string) =>
  Array.from(root.querySelectorAll<HTMLElement>('section.decision')).find(s => s.querySelector('h2')?.textContent?.trim() === title)!;

const button = (root: HTMLElement, text: string) =>
  Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(b => b.textContent?.trim() === text)!;

function type(input: HTMLInputElement | HTMLSelectElement, value: string, event = 'change'): void {
  input.value = value;
  input.dispatchEvent(new Event(event));
}

describe('GraySpacePageComponent', () => {
  it('drafts an empty enclave from the network answers on open, and again on Draft from scenario', async () => {
    const drafted: EnclaveSpec = { ...newSpec(), sites: [{ name: 'kbwa-corp', attach: { router: 'com-por' }, segments: [{ name: 'corp-lan' }] }],
      hosts: [{ name: 'dc01', segment: 'corp-lan', image: 'ubuntu-24.04-vm', roles: [], labels: { 'chronicle.of': 'host-dc01' } }] };
    const { fixture, api, root } = await render(undefined, undefined, undefined, drafted);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.draftEnclave).toHaveBeenCalledTimes(1);
    expect(root.textContent).toContain('Drafted from the scenario’s network answers');
    root.querySelector<HTMLButtonElement>('[data-testid="enclave-draft"]')!.click();
    expect(api.draftEnclave).toHaveBeenCalledTimes(2);
  });

  it('leaves an empty enclave empty when there is nothing to draft from', async () => {
    const { api, root } = await render();

    expect(api.draftEnclave).toHaveBeenCalledTimes(1);
    expect(root.textContent).not.toContain('Drafted from the scenario’s network answers');
    expect(root.querySelector('[role="alert"]')?.textContent ?? '').not.toContain('422');
  });

  it('lays out every GraySpace decision in order, with the network answers in the section they feed', async () => {
    const { root } = await render();

    expect(Array.from(root.querySelectorAll('section.decision:not(.debug) h2')).map(h => h.textContent?.trim())).toEqual([
      'Connection', 'Core', 'Enclave', 'Sites and Segments', 'Hosts', 'Role Settings', 'DNS and Certificates', 'Network Conditions', 'Deploy', 'Executions'
    ]);
    const sites = section(root, 'Sites and Segments').querySelector('.answers')!;
    expect(sites.textContent).toContain('IT Network: Corporate services');
    expect(sites.textContent).toContain('No answer yet');
    expect(section(root, 'Connection').querySelector('.answers')).toBeNull();
  });

  it('sends executions to the scenario’s Executions page, the one place they are managed', async () => {
    const { root } = await render();

    const executions = section(root, 'Executions');
    expect(executions.querySelector('[data-testid="executions-moved"]')?.textContent).toContain('its own GraySpace deployment');
    expect(executions.querySelector('[data-testid="executions-link"]')?.getAttribute('href')).toBe('/scenarios/7/executions');
    expect(executions.querySelector('[data-testid="run-start"]')).toBeNull();
  });

  it('shows what the connected GraySpace offers, and why a part is missing', async () => {
    const { root } = await render();

    expect(root.querySelector('.pill')?.textContent).toContain('Connected to http://gs.local:8000');
    const map = root.querySelector<HTMLAnchorElement>('a.map-link')!;
    expect(map.getAttribute('href')).toBe('http://gs.local:8000/');
    expect(map.target).toBe('_blank');
    const summary = root.querySelector('[data-testid="server-summary"]')!;
    expect(Array.from(summary.querySelectorAll('span')).map(s => s.textContent?.trim()))
      .toEqual(['No core deployed', '1 image, 2 roles', 'Capacity unknown', 'Runs jobs']);
    expect(section(root, 'Connection').textContent).toContain('192.168.0.0/16');
    expect(section(root, 'Core').textContent).toContain('3 of 3 running');
    expect(section(root, 'Hosts').textContent).toContain('ubuntu-24.04-vm');
    expect(section(root, 'Role Settings').textContent).toContain('client_url');
    expect(section(root, 'DNS and Certificates').textContent).toContain('GrayTrust');
    expect(section(root, 'Network Conditions').textContent).toContain('lum-chi:are-ash');
    expect(section(root, 'Sites and Segments').textContent).toContain('GraySpace refused it: Not Found');
  });

  it('with no core deployed, shows what the server has, and why DNS and certificates are missing', async () => {
    const noBase = 'GraySpace refused it: The deployed core version is unknown or not a shipped version; name one with ?version=';
    const { root } = await render(undefined, undefined, { server: offers.server, problems: { capabilities: noBase } });

    expect(section(root, 'Connection').textContent).toContain('192.168.0.0/16');
    expect(section(root, 'Hosts').textContent).toContain('ubuntu-24.04-vm');
    expect(section(root, 'DNS and Certificates').textContent).toContain(noBase);
  });

  it('sums up the connected GraySpace under the pill: its core, what it offers, capacity, and why it can’t run jobs', async () => {
    const reason = 'The core’s SSH key (.ssh/terraform_key) is missing; deploy the core first';
    const server = {
      ...offers.server!, jobs: false, jobs_unavailable_reason: reason,
      core: { name: 'grayspace/2026.10', scope: 'full' },
      capacity: { node: 'pve', cpus: 16, memory_free: 12 * 1024 ** 3, memory_total: 64 * 1024 ** 3 }
    };
    const { root } = await render(undefined, undefined, { ...offers, server });

    const spans = Array.from(root.querySelectorAll('[data-testid="server-summary"] span'));
    expect(spans.map(s => s.textContent?.trim())).toEqual([
      'Core grayspace/2026.10 (full)', '1 image, 2 roles', expect.stringMatching(/^pve: 16 CPUs, 12(\.0)? GiB of 64(\.0)? GiB free$/)
    ]);
    expect(root.querySelector('[data-testid="jobs-reason"]')?.textContent?.trim()).toBe(`Can’t run jobs yet. ${reason}`);
    // Second line, straight under the connection, before the summary.
    const overview = root.querySelector('.overview')!;
    expect(Array.from(overview.children).map(c => c.getAttribute('data-testid') ?? c.className).slice(0, 3))
      .toEqual(['overview-top', 'jobs-reason', 'server-summary']);
  });

  it('says only that it can’t run jobs yet when GraySpace doesn’t say why', async () => {
    const server = { ...offers.server!, jobs: false, jobs_unavailable_reason: null };
    const { root } = await render(undefined, undefined, { ...offers, server });

    expect(root.querySelector('[data-testid="jobs-reason"]')?.textContent?.trim()).toBe('Can’t run jobs yet');
  });

  it('says Deploy everything deploys the core when a missing core is all that stops enclave jobs', async () => {
    const server = { ...offers.server!, jobs: false, jobs_unavailable_reason: 'Nothing is deployed; deploy the core first', core_jobs: true };
    const core = { version: null, status: 'not_deployed', routers: { expected: 0 }, bgp: {} };
    const { root } = await render(undefined, undefined, { ...offers, server, core } as typeof offers);

    expect(root.querySelector('[data-testid="jobs-reason"]')?.textContent?.trim()).toBe('Enclaves need a core first. Deploy everything deploys it.');
  });

  it('links the map through the browser’s own host when the API reaches GraySpace on a Docker-internal address', async () => {
    const { root } = await render({ connected: true, answering: true, url: 'http://172.17.0.1:8080', connectedBy: 'dev', since: '2026-11-06T09:00:00Z' });

    expect(root.querySelector('.pill')?.textContent).toContain('Connected to http://172.17.0.1:8080');
    expect(root.querySelector<HTMLAnchorElement>('a.map-link')!.getAttribute('href')).toBe(`http://${location.hostname}:8080/`);
  });

  it('links GraySpace’s map at the server, not under the saved deployment’s path', async () => {
    const { root } = await render({ connected: true, answering: true, url: 'http://gs.local:8080/deployments/abc', connectedBy: 'dev', since: '2026-11-06T09:00:00Z' });

    expect(root.querySelector<HTMLAnchorElement>('a.map-link')!.getAttribute('href')).toBe('http://gs.local:8080/');
  });

  it('says it’s checking GraySpace until the check answers', async () => {
    const { root } = await render(null);

    expect(root.querySelector('.pill')?.textContent).toContain('Checking GraySpace');
    expect(root.querySelector('.pill')?.classList.contains('on')).toBe(false);
  });

  it('says so when the saved GraySpace doesn’t answer, and still offers Reconnect and Disconnect', async () => {
    const problem = 'GraySpace at http://gs.local:8000 didn’t answer (Connection refused). Check the address, and that the builder’s API can reach it.';
    const { root, api } = await render({ connected: true, answering: false, problem, url: 'http://gs.local:8000', connectedBy: 'dev', since: '2026-11-06T09:00:00Z' });

    const pill = root.querySelector('.pill')!;
    expect(pill.textContent).toContain('Not answering: http://gs.local:8000');
    expect(pill.classList.contains('on')).toBe(false);
    expect(root.querySelector('a.map-link')).toBeNull();
    expect(root.querySelector('[data-testid="server-summary"]')).toBeNull();
    expect(section(root, 'Connection').textContent).toContain('isn’t answering now');
    expect(section(root, 'Connection').querySelector('.error')?.textContent).toContain(problem);
    expect(button(root, 'Reconnect')).toBeTruthy();
    expect(button(root, 'Disconnect')).toBeTruthy();
    expect(root.querySelector('.quick')).toBeNull();
    expect(button(root, 'Validate').disabled).toBe(true);
    expect(api.getGraySpaceOffers).not.toHaveBeenCalled();
    expect(api.followEnclave).not.toHaveBeenCalled();
  });

  it('leaves connecting to an admin, and waits for a connection to deploy', async () => {
    const { root, api } = await render({ connected: false }, { user: 'lee', admin: false });

    expect(root.querySelector('.pill')?.textContent).toContain('Not connected to GraySpace');
    expect(section(root, 'Connection').textContent).toContain('An admin connects GraySpace here.');
    expect(section(root, 'Connection').querySelector('form')).toBeNull();
    expect(button(root, 'Validate').disabled).toBe(true);
    expect(button(root, 'Create instance').disabled).toBe(true);
    expect(api.getGraySpaceOffers).not.toHaveBeenCalled();
  });

  it('connects as an admin, then loads the offers and forgets the typed token', async () => {
    const { fixture, root, api } = await render({ connected: false });
    const [address, token] = Array.from(section(root, 'Connection').querySelectorAll<HTMLInputElement>('input'));

    type(address, 'http://gs.local:8000', 'input');
    type(token, 's3cret', 'input');
    await fixture.whenStable();
    button(root, 'Connect').click();
    await fixture.whenStable();

    expect(api.connectGraySpace).toHaveBeenCalledWith('http://gs.local:8000', 's3cret', '');
    expect(api.getGraySpaceOffers).toHaveBeenCalled();
    expect(root.querySelector('.pill')?.textContent).toContain('Connected to http://gs.local:8000');
    expect((section(root, 'Connection').querySelectorAll<HTMLInputElement>('input')[1]).value).toBe('');
  });

  it('shows a spinner while connecting, and Connect can be pressed again to try again', async () => {
    const { fixture, root, api } = await render({ connected: false });
    const attempts: Subject<GraySpaceStatus>[] = [];
    api.connectGraySpace.mockImplementation(() => {
      attempts.push(new Subject<GraySpaceStatus>());
      return attempts.at(-1)!;
    });
    const [address, token] = Array.from(section(root, 'Connection').querySelectorAll<HTMLInputElement>('input'));
    type(address, 'http://10.255.255.1:8000', 'input');
    type(token, 's3cret', 'input');
    await fixture.whenStable();

    button(root, 'Connect').click();
    await fixture.whenStable();
    expect(section(root, 'Connection').querySelector('.connecting .spinner')).not.toBeNull();
    expect(section(root, 'Connection').querySelector('.connecting')?.textContent).toContain('Connecting to http://10.255.255.1:8000');
    expect(button(root, 'Connect').disabled).toBe(false);

    type(address, 'http://gs.local:8000', 'input');
    await fixture.whenStable();
    button(root, 'Connect').click();
    await fixture.whenStable();
    expect(api.connectGraySpace).toHaveBeenLastCalledWith('http://gs.local:8000', 's3cret', '');
    expect(attempts[0].observed).toBe(false);

    attempts[1].error(new HttpErrorResponse({ status: 502, error: { code: 'GRAYSPACE_UNREACHABLE', message: 'GraySpace at http://gs.local:8000 didn’t answer.' } }));
    await fixture.whenStable();
    expect(section(root, 'Connection').querySelector('.connecting')).toBeNull();
    expect(section(root, 'Connection').querySelector('.error')?.textContent).toContain('didn’t answer');
    expect(button(root, 'Connect').disabled).toBe(false);
  });

  it('builds the enclave as a draft: sites, segments, hosts, roles and their settings', async () => {
    const { fixture, root, api } = await render();

    button(root, 'Add site').click();
    await fixture.whenStable();
    button(root, 'Add host').click();
    await fixture.whenStable();
    const client = Array.from(section(root, 'Hosts').querySelectorAll<HTMLInputElement>('input[type="checkbox"]'))
      .find(c => c.parentElement?.textContent?.includes('ghosts-client'))!;
    client.checked = true;
    client.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    const clientUrl = Array.from(section(root, 'Role Settings').querySelectorAll<HTMLLabelElement>('label')).find(l => l.textContent?.includes('ghosts-client.client_url'))!;
    type(clientUrl.querySelector('input')!, 'http://ghosts:5000/client.zip');
    await fixture.whenStable();

    const spec = api.putEnclave.mock.lastCall![1] as EnclaveSpec;
    expect(spec.sites).toEqual([{ name: 'site-1', attach: { isp: 'Lumen' }, segments: [{ name: 'segment-1' }] }]);
    expect(spec.hosts).toEqual([{ name: 'host-1', image: 'ubuntu-24.04-vm', segment: 'segment-1', roles: ['ghosts-client'] }]);
    expect(spec.role_vars).toEqual({ 'ghosts-client': { client_url: 'http://ghosts:5000/client.zip' } });
    expect(api.validateEnclave).not.toHaveBeenCalled();
  });

  it('validates and saves to GraySpace, showing the findings and the version', async () => {
    const { fixture, root, api } = await render();

    button(root, 'Validate').click();
    await fixture.whenStable();
    expect(api.validateEnclave).toHaveBeenCalledWith(7);
    expect(root.querySelector('.findings')?.textContent).toContain('The enclave has no sites');

    button(root, 'Save').click();
    await fixture.whenStable();
    expect(root.querySelector('.note')?.textContent).toContain('Saved to GraySpace as version abcdef012345');
    expect(section(root, 'Enclave').textContent).toContain('abcdef012345');
  });

  it('creates an instance and follows its job, offering a retry when it fails', async () => {
    const { fixture, root, api } = await render();
    api.followEnclave.mockReturnValue(of(failedJob));

    button(root, 'Create instance').click();
    await fixture.whenStable();

    expect(api.createInstance).toHaveBeenCalledWith(7, '', '');
    const deploy = section(root, 'Deploy');
    expect(deploy.textContent).toContain('create job job-1: failed at apply');
    expect(deploy.textContent).toContain('terraform apply failed');
    expect(deploy.querySelector('.log')?.textContent).toContain('apply failed');
    expect(button(root, 'Retry').disabled).toBe(false);
    expect(button(root, 'Cancel').disabled).toBe(true);
    expect(button(root, 'Destroy instance').disabled).toBe(false);
  });

  it('shows a refused create’s message and GraySpace’s findings', async () => {
    const { fixture, root, api } = await render();
    api.createInstance.mockReturnValue(throwError(() => new HttpErrorResponse({
      status: 422,
      error: {
        code: 'GRAYSPACE_REFUSED', message: 'GraySpace refused it: 1 finding(s): hosts[0].image: unknown image',
        detail: { findings: [{ code: 'IMAGE_UNKNOWN', severity: 'error', path: 'hosts[0].image', message: 'unknown image' }] }
      }
    })));

    button(root, 'Create instance').click();
    await fixture.whenStable();

    expect(root.querySelector('.note')?.textContent).toContain('GraySpace refused it');
    expect(root.querySelector('.findings tr.is-error')?.textContent).toContain('hosts[0].image');
  });

  it('lets an admin check a core version, deploy it once the check passes, and follow its job', async () => {
    const versions = [{ name: 'grayspace/2026.10', deployed: true }, { name: 'grayspace/2026.11', deployed: false }];
    const { fixture, root, api } = await render(undefined, undefined, { ...offers, versions });
    const base = section(root, 'Core');
    expect(button(root, 'Deploy core').disabled).toBe(true);

    type(base.querySelector<HTMLSelectElement>('select[aria-label="Core version"]')!, 'grayspace/2026.11');
    type(base.querySelector<HTMLSelectElement>('select[aria-label="Core scope"]')!, 'tier1');
    button(root, 'Check').click();
    await fixture.whenStable();

    expect(api.getBasePreflight).toHaveBeenCalledWith(7, 'grayspace/2026.11', 'tier1');
    expect(base.textContent).toContain('Proxmox answers');
    api.followBase.mockReturnValue(of({ job: { id: 'job-b1', kind: 'deploy_base', state: 'running', stage: 'terraform' }, log: 'terraform apply\n' }));
    button(root, 'Deploy core').click();
    await fixture.whenStable();

    expect(api.baseAction).toHaveBeenCalledWith(7, 'deploy', 'grayspace/2026.11', 'tier1');
    expect(base.textContent).toContain('deploy_base job job-b1: running at terraform');
    expect(base.querySelector('.log')?.textContent).toContain('terraform apply');
    expect(button(root, 'Configure core').disabled).toBe(true);
    expect(button(root, 'Cancel core job').disabled).toBe(false);
  });

  it('asks before destroying the core, and shows GraySpace’s refusal while instances are live', async () => {
    const { fixture, root, api } = await render();
    const asked = vi.spyOn(window, 'confirm').mockReturnValue(true);
    api.destroyBase.mockReturnValue(throwError(() => new HttpErrorResponse({
      status: 409, error: { code: 'GRAYSPACE_REFUSED', message: 'GraySpace refused it: 2 slice instance(s) are live (harborbl, mer); destroy them first' }
    })));

    button(root, 'Destroy core').click();
    await fixture.whenStable();

    expect(asked).toHaveBeenCalled();
    expect(section(root, 'Core').querySelector('.note')?.textContent).toContain('harborbl, mer');
    asked.mockRestore();
  });

  it('shows everyone the core, and leaves changing it to an admin', async () => {
    const { root } = await render(undefined, { user: 'lee', admin: false });
    const base = section(root, 'Core');

    expect(base.textContent).toContain('3 of 3 running');
    expect(base.textContent).toContain('An admin deploys, configures or destroys the core.');
    expect(base.querySelector('button')).toBeNull();
  });

  describe('Deploy everything', () => {
    const alpine = { name: 'alpine-3.22', type: 'lxc', os_family: 'alpine', cores: 1, memory: 256, disk: 4 };
    const server = { ...offers.server!, images: [...offers.server!.images, alpine] };
    const nothing: GraySpaceOffers = {
      server, versions: [{ name: 'grayspace/2026.10', deployed: false }],
      core: { version: null, status: 'not_deployed', routers: { expected: 0 }, bgp: {} }, problems: {},
      // With no core deployed the API still gives what the shipped version would offer.
      attachmentPoints: offers.attachmentPoints, map: offers.map
    };
    const ready: FollowView = {
      enclave: failedJob.enclave, instance: { id: 'cyberant', state: 'ready' },
      job: { id: 'job-1', kind: 'create_instance', state: 'succeeded', finished: '2026-11-06T21:10:00Z' }
    };
    // What the API drafts for a scenario with no network yet: a small office.
    const office: EnclaveSpec = {
      ...newSpec(), sites: [{ name: 'office', attach: { isp: 'Lumen' }, segments: [{ name: 'lan' }] }],
      hosts: [{ name: 'dc01', image: 'ubuntu-24.04', segment: 'lan', roles: [] }]
    };
    const quick = (root: HTMLElement) => root.querySelector('.quick')?.textContent ?? '';

    it('starts one rollout with the chosen core and follows it to the end', async () => {
      const { root, api } = await render(undefined, undefined, nothing);
      api.followEnclave.mockReturnValue(of(ready));

      button(root, 'Deploy everything').click();
      await vi.waitFor(() => expect(quick(root)).toContain('Deployed'));

      expect(api.deployEverything).toHaveBeenCalledWith(7, 'grayspace/2026.10', 'tier1');
      // GraySpace does the rest: the page starts no core job and no instance of its own.
      expect(api.baseAction).not.toHaveBeenCalled();
      expect(api.createInstance).not.toHaveBeenCalled();
      expect(quick(root)).toContain('instance cyberant is ready');
    });

    it('says where a failed rollout stopped, and why there is no Player view', async () => {
      const { root, api } = await render();
      api.deployEverything.mockReturnValue(of({
        enclave: failedJob.enclave, graySpace: { job: { id: 'job-r1', kind: 'rollout', state: 'queued' } }, playerProblem: 'No Player view: no Crucible connection.'
      }));
      const stopped: FollowView = {
        enclave: failedJob.enclave,
        job: { id: 'job-r1', kind: 'rollout', state: 'failed', stage: 'base', finished: '2026-11-06T21:00:00Z' }
      };
      api.followEnclave.mockReturnValue(of(stopped));

      button(root, 'Deploy everything').click();
      await vi.waitFor(() => expect(quick(root)).toContain('failed at base'));

      expect(quick(root)).toContain('No Player view');
    });

    it('with everything deployed already, says so', async () => {
      const { root, api } = await render();
      api.deployEverything.mockReturnValue(of({ enclave: failedJob.enclave, graySpace: null, note: 'Everything is already deployed.' }));

      button(root, 'Deploy everything').click();
      await vi.waitFor(() => expect(quick(root)).toContain('already deployed'));
    });

    it('says so when GraySpace did not say whether the deployment started, with the reference to look it up by', async () => {
      const { root, api } = await render();
      api.deployEverything.mockReturnValue(of({
        enclave: failedJob.enclave, graySpace: null, outcome: 'unknown', operation: '0HN7:00000042',
        note: 'GraySpace didn’t answer when asked to deploy, so Mission Control can’t say whether the deployment started.'
      }));

      button(root, 'Deploy everything').click();
      await vi.waitFor(() => expect(quick(root)).toContain('can’t say whether the deployment started'));

      expect(quick(root)).toContain('Reference 0HN7:00000042');
      expect(quick(root)).not.toContain('Deployed');
    });

    it('does not call a deploy failed when Mission Control itself gave no answer', async () => {
      const { root, api } = await render();
      api.deployEverything.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));

      button(root, 'Deploy everything').click();
      await vi.waitFor(() => expect(quick(root)).toContain('can’t say whether the deployment started'));

      expect(quick(root)).toContain('safe to press again');
    });

    it('gives the reference with a refusal', async () => {
      const { root, api } = await render();
      api.deployEverything.mockReturnValue(throwError(() => new HttpErrorResponse({
        status: 422, error: { code: 'ENCLAVE_INVALID', message: 'GraySpace can’t build this enclave, so nothing was deployed: hosts: no room.' },
        headers: new HttpHeaders({ 'X-Operation-Id': '0HN7:00000043' })
      })));

      button(root, 'Deploy everything').click();
      await vi.waitFor(() => expect(quick(root)).toContain('nothing was deployed'));

      expect(quick(root)).toContain('Reference 0HN7:00000043');
    });

    it('keeps the GraySpace calls closed, and reads them when an administrator opens them', async () => {
      const { root, api, fixture } = await render();
      const panel = root.querySelector<HTMLDetailsElement>('[data-testid="gs-calls"]')!;

      // A card of its own after the numbered steps, inside the sheet.
      const card = panel.closest('section.decision')!;
      expect(card.querySelector('h2')?.textContent).toBe('Debug');
      expect(card).toBe(root.querySelector('section.sheet')!.lastElementChild);
      expect(panel.querySelector('summary')?.textContent).toBe('GraySpace Calls Details');
      expect(panel.open).toBe(false);
      expect(api.getGraySpaceCalls).not.toHaveBeenCalled();
      panel.open = true;
      panel.dispatchEvent(new Event('toggle'));
      fixture.detectChanges();

      expect(api.getGraySpaceCalls).toHaveBeenCalledWith(7);
      expect(panel.textContent).toContain('POST /deployments/s4o0/api/v1/deploy');
      expect(panel.textContent).toContain('409');
      expect(panel.textContent).toContain('"prefix": "cyberant"');
    });

    it('has a Player view ticked by default, and saves it when it is changed', async () => {
      const { root, api, fixture } = await render();
      const box = root.querySelector<HTMLInputElement>('[data-testid="player-view"]')!;

      expect(box.checked).toBe(true);
      box.click();
      fixture.detectChanges();

      expect(api.setPlayerView).toHaveBeenCalledWith(7, false);
    });
  });

  it('shows an Editor the editing and saving steps but none of the deploy controls', async () => {
    const { root } = await render(undefined, { user: 'pat', admin: false, roles: [], permissions: [] }, offers, null, { edit: true, deploy: false });
    for (const id of ['step-plan', 'step-create', 'step-cancel', 'step-retry', 'step-destroy', 'deploy-everything'])
      expect(root.querySelector(`[data-testid="${id}"]`), id).toBeNull();
    expect(root.querySelector('[data-testid="step-validate"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="step-save"]')).not.toBeNull();
    expect(section(root, 'Enclave').querySelector<HTMLFieldSetElement>('fieldset.offers-edit')!.disabled).toBe(false);
  });

  it('shows a Participant the enclave read-only, with nothing to save or deploy', async () => {
    const { root } = await render(undefined, { user: 'sam', admin: false, roles: [], permissions: [] }, offers, null, { edit: false, deploy: false });
    expect(section(root, 'Enclave').querySelector<HTMLFieldSetElement>('fieldset.offers-edit')!.disabled).toBe(true);
    for (const id of ['step-validate', 'step-save', 'step-plan', 'step-create', 'step-destroy', 'deploy-everything'])
      expect(root.querySelector(`[data-testid="${id}"]`), id).toBeNull();
  });

  it('lets a Deployer deploy without editing', async () => {
    const { root } = await render(undefined, { user: 'ro', admin: false, roles: ['Range Operator'], permissions: ['SeeAllScenarios', 'DeployAny'] }, offers, null, { edit: false, deploy: true });
    expect(root.querySelector('[data-testid="step-create"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="step-destroy"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="step-save"]')).toBeNull();
    expect(section(root, 'Enclave').querySelector<HTMLFieldSetElement>('fieldset.offers-edit')!.disabled).toBe(true);
  });

  it('asks GraySpace nothing about a scenario that is not deployed for review, and says an execution builds it', async () => {
    const { api, root } = await render(undefined, undefined, undefined, null, undefined, { state: 'off', shared: false });

    expect(api.getGraySpaceOffers).not.toHaveBeenCalled();
    expect(api.followEnclave).not.toHaveBeenCalled();
    expect(api.followBase).not.toHaveBeenCalled();
    expect(root.querySelector<HTMLInputElement>('[data-testid="review"]')!.checked).toBe(false);
    expect(root.querySelector('[data-testid="review-pill"]')!.textContent).toContain('Nothing of this scenario is in GraySpace');
    expect(root.querySelector('[data-testid="review-state"]')!.textContent).toContain('checked and built when you execute');
    expect(root.querySelector<HTMLButtonElement>('[data-testid="deploy-everything"]')!.disabled).toBe(true);
    for (const id of ['step-validate', 'step-save', 'step-plan', 'step-create'])
      expect(root.querySelector<HTMLButtonElement>(`[data-testid="${id}"]`)!.disabled, id).toBe(true);
    // The design is still Mission Control's to draft and change.
    expect(root.querySelector<HTMLButtonElement>('[data-testid="enclave-draft"]')!.disabled).toBe(false);
  });

  it('makes the scenario a deployment when the box is ticked, and removes it when unticked and confirmed', async () => {
    const { fixture, api, root } = await render(undefined, undefined, undefined, null, undefined, { state: 'off', shared: false });
    const box = () => root.querySelector<HTMLInputElement>('[data-testid="review"]')!;

    box().click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.setReview).toHaveBeenCalledWith(7, true);
    expect(api.getGraySpaceOffers).toHaveBeenCalledTimes(1);
    expect(root.querySelector('[data-testid="review-pill"]')!.textContent).toContain('s9zz');
    expect(root.querySelector<HTMLButtonElement>('[data-testid="step-validate"]')!.disabled).toBe(false);

    const asked = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true);
    box().click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.setReview).toHaveBeenCalledTimes(1);   // kept
    expect(box().checked).toBe(true);

    box().click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.setReview).toHaveBeenLastCalledWith(7, false);
    expect(box().checked).toBe(false);
    expect(root.querySelector<HTMLButtonElement>('[data-testid="step-validate"]')!.disabled).toBe(true);
    asked.mockRestore();
  });

  it('reads the other scenario’s deployment when the scenario changes, and shows nothing of the first meanwhile', async () => {
    const { fixture, api } = await render(undefined, undefined, undefined, null, undefined, { state: 'on', shared: false });
    expect(api.getGraySpaceOffers).toHaveBeenCalledTimes(1);

    (TestBed.inject(WorkspaceStore).scenarioId as unknown as WritableSignal<number>).set(8);
    await fixture.whenStable();

    expect(api.getReview).toHaveBeenLastCalledWith(8);
    expect(api.getGraySpaceOffers).toHaveBeenCalledTimes(2);
    expect(api.followEnclave).toHaveBeenLastCalledWith(8);
  });

  it('hides the box when one deployment is shared by everything', async () => {
    const { root } = await render(undefined, undefined, undefined, null, undefined, { state: 'on', shared: true });
    expect(root.querySelector('[data-testid="review"]')).toBeNull();
    expect(root.querySelector<HTMLButtonElement>('[data-testid="step-validate"]')!.disabled).toBe(false);
  });
});
