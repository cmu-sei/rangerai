import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { GuideComponent } from './guide.component';
import { CONCEPTS, GLOSSARY, PAGES } from './help-content';
import { HelpService } from './help.service';

@Component({ template: '' })
class Page {}

async function render(url: string) {
  TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', component: Page }])] });
  await TestBed.inject(Router).navigateByUrl(url);
  const help = TestBed.inject(HelpService);
  const fixture = TestBed.createComponent(GuideComponent);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  return { fixture, help, root: fixture.nativeElement as HTMLElement };
}

async function settle(fixture: ComponentFixture<unknown>) {
  fixture.detectChanges();
  await fixture.whenStable();
}

const text = (root: HTMLElement, selector: string) => root.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim();
const texts = (root: HTMLElement, selector: string) => [...root.querySelectorAll(selector)].map(e => e.textContent?.replace(/\s+/g, ' ').trim());

describe('GuideComponent', () => {
  afterEach(() => document.body.querySelectorAll('app-guide, div[ng-version]').forEach(e => e.remove()));

  it('is closed until opened', async () => {
    const { root } = await render('/');

    expect(root.querySelector('.guide')).toBeNull();
  });

  it('is a labelled dialog that doesn’t block the page, with the search focused', async () => {
    const { fixture, help, root } = await render('/');
    help.show();
    await settle(fixture);

    const guide = root.querySelector('.guide')!;
    expect(guide.getAttribute('role')).toBe('dialog');
    expect(guide.getAttribute('aria-modal')).toBe('false');
    expect(root.querySelector(`#${guide.getAttribute('aria-labelledby')}`)!.textContent).toBe('Guide');
    expect(document.activeElement).toBe(root.querySelector('input[type="search"]'));
  });

  it('opens on what this page is for and what to do', async () => {
    const { fixture, help, root } = await render('/');
    help.show();
    await settle(fixture);

    expect(text(root, '.display')).toBe('Events');
    expect(text(root, '.eyebrow:not(#guide-title)')).toBe('Start Here');
    expect(text(root, '.lead')).toBe(PAGES.events.lead);
    expect(root.querySelectorAll('.steps li').length).toBe(PAGES.events.steps.length);
    expect(root.querySelectorAll('.notes li').length).toBe(PAGES.events.notes!.length);
    expect(root.querySelector('.done')).toBeNull();
    expect(texts(root, 'h4.rule')).toEqual(['Steps', 'Notes']);
  });

  it('has help for every page a person can reach', async () => {
    const pages: [string, string][] = [
      ['/events/harbor-ttx', 'Event Record'],
      ['/events/harbor-ttx/subscribers', 'Subscribers'],
      ['/login', 'Sign In'],
      ['/password', 'Change Password'],
      ['/users', 'Users']
    ];
    const { fixture, help, root } = await render('/');
    help.show();
    for (const [url, name] of pages) {
      await TestBed.inject(Router).navigateByUrl(url);
      await settle(fixture);
      expect(text(root, '.display')).toBe(name);
      expect(root.querySelectorAll('.steps li').length).toBeGreaterThan(0);
    }
  });

  it('shows Result on a page that has one', async () => {
    const { fixture, help, root } = await render('/password');
    help.show();
    await settle(fixture);

    expect(text(root, '.done')).toBe(PAGES.password.done);
  });

  it('switches sections with real tabs that say which is selected', async () => {
    const { fixture, help, root } = await render('/');
    help.show();
    await settle(fixture);
    const tabs = [...root.querySelectorAll<HTMLButtonElement>('[role="tablist"] button[role="tab"]')];
    const selected = () => tabs.map(t => t.getAttribute('aria-selected'));

    expect(tabs.map(t => t.textContent?.trim())).toEqual(['On This Page', 'How It Works', 'Glossary']);
    expect(selected()).toEqual(['true', 'false', 'false']);

    tabs[1].click();
    await settle(fixture);
    expect(selected()).toEqual(['false', 'true', 'false']);
    expect(root.querySelector('[role="tabpanel"]')!.getAttribute('aria-labelledby')).toBe(tabs[1].id);
    expect(texts(root, '.how .c-title')).toEqual(CONCEPTS.map(c => c.title));
    expect(texts(root, '[data-id="record"] .points strong')).toEqual(['World.', 'Intent.', 'As Built.', 'As Run.', 'Lessons.']);
    expect(texts(root, '[data-id="audiences"] .points strong')).toEqual(['Participant.', 'Exercise control.', 'Designer.']);

    tabs[2].click();
    await settle(fixture);
    expect(help.section()).toBe('glossary');
    expect(root.querySelectorAll('.glossary .term').length).toBe(GLOSSARY.length);
  });

  it('lists the glossary in order under its letters, and marks the term it was opened at', async () => {
    const { fixture, help, root } = await render('/');
    help.show('glossary', 'entry');
    await settle(fixture);

    const terms = texts(root, '.glossary dt') as string[];
    expect(terms).toEqual([...terms].sort((a, b) => a.localeCompare(b)));
    expect(texts(root, '.letters button')).toEqual([...new Set(terms.map(t => t[0].toUpperCase()))]);
    expect(text(root, '.term.focused dt')).toBe('Entry');
  });

  it('searches the glossary, the concepts and the pages at once', async () => {
    const { fixture, help, root } = await render('/');
    help.show();
    help.query.set('ground truth');
    await settle(fixture);

    expect(root.querySelector('[role="tablist"]')).toBeNull();
    expect(texts(root, '.results dt')).toContain('Ground truth');
    expect(texts(root, '.results .c-title')).toContain('Who Sees What');
    expect(text(root, '.results > .eyebrow')).toMatch(/^\d+ Results? for “ground truth”$/);

    help.query.set('archive');
    await settle(fixture);
    expect(texts(root, '.results .c-title')).toContain('Events');

    help.query.set('zzzz');
    await settle(fixture);
    expect(text(root, '.nothing')).toContain('Nothing matches “zzzz”');
  });

  it('searches as the person types', async () => {
    const { fixture, help, root } = await render('/');
    help.show();
    await settle(fixture);
    const input = root.querySelector<HTMLInputElement>('input[type="search"]')!;

    input.value = 'rung';
    input.dispatchEvent(new Event('input'));
    await settle(fixture);

    expect(help.query()).toBe('rung');
    expect(texts(root, '.results dt')).toContain('Rung');
  });

  it('opens with ? from anywhere but a text field, and closes with Esc and with its close button', async () => {
    const { fixture, help, root } = await render('/');
    const press = (key: string, target: EventTarget = document.body) =>
      target.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }));

    press('?');
    expect(help.open()).toBe(true);

    press('Escape');
    expect(help.open()).toBe(false);

    const input = document.createElement('input');
    document.body.appendChild(input);
    press('?', input);
    expect(help.open()).toBe(false);
    input.remove();

    help.show();
    await settle(fixture);
    root.querySelector<HTMLButtonElement>('button.close')!.click();
    expect(help.open()).toBe(false);
  });

  it('gives the focus back to what opened it', async () => {
    const { fixture, help } = await render('/');
    const opener = document.createElement('button');
    document.body.appendChild(opener);
    opener.focus();

    help.show();
    await settle(fixture);
    expect(document.activeElement).not.toBe(opener);

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    expect(document.activeElement).toBe(opener);
    opener.remove();
  });
});

describe('help content', () => {
  it('gives every term and concept its own id', () => {
    for (const ids of [GLOSSARY.map(t => t.id), CONCEPTS.map(c => c.id)]) expect(new Set(ids).size).toBe(ids.length);
  });
});
