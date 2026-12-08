import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { HelpService, pageOf } from './help.service';

@Component({ template: '' })
class Page {}

function setup() {
  TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', component: Page }])] });
  return { help: TestBed.inject(HelpService), router: TestBed.inject(Router) };
}

describe('pageOf', () => {
  it('names the page a URL shows', () => {
    expect(pageOf('/')).toBe('events');
    expect(pageOf('/?x=1')).toBe('events');
    expect(pageOf('/events/harbor-ttx')).toBe('event');
    expect(pageOf('/events/harbor-ttx#asRun')).toBe('event');
    expect(pageOf('/events/harbor-ttx/subscribers')).toBe('subscribers');
    expect(pageOf('/events/subscribers')).toBe('event');
    expect(pageOf('/login?returnUrl=%2Fevents%2Fa')).toBe('login');
    expect(pageOf('/password')).toBe('password');
    expect(pageOf('/users')).toBe('users');
    expect(pageOf('/nowhere')).toBe('events');
  });
});

describe('HelpService', () => {
  it('opens the Guide on a section, at a concept or term, and toggles it shut', () => {
    const { help } = setup();
    expect(help.open()).toBe(false);

    help.show('glossary', 'entry');
    expect([help.open(), help.section(), help.focus()]).toEqual([true, 'glossary', 'entry']);

    help.toggle();
    expect(help.open()).toBe(false);

    help.toggle();
    expect([help.open(), help.section(), help.focus()]).toEqual([true, 'page', null]);
  });

  it('clears the search each time it opens', () => {
    const { help } = setup();
    help.show();
    help.query.set('entry');
    help.close();

    help.show('how');
    expect(help.query()).toBe('');
  });

  it('gives the focus back to what had it when the Guide closes', () => {
    const { help } = setup();
    const opener = document.createElement('button');
    const other = document.createElement('button');
    document.body.append(opener, other);
    opener.focus();

    help.show();
    other.focus();
    help.show('glossary'); // already open: the opener is still where the focus goes back
    help.close();

    expect(document.activeElement).toBe(opener);
    opener.remove();
    other.remove();
  });

  it('follows the page as the person moves', async () => {
    const { help, router } = setup();
    expect(help.page()).toBe('events');

    await router.navigateByUrl('/events/harbor-ttx/subscribers');
    expect(help.page()).toBe('subscribers');

    await router.navigateByUrl('/users');
    expect(help.page()).toBe('users');
  });
});
