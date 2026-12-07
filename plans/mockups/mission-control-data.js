// Sample data and shared behaviour for the scenario and execution mockups. One fictional scenario, used on both pages.
const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];

const OBJECTIVES = [
  { id: 'O-1', name: 'Detect and triage', text: 'Spot the break-in and decide it is an incident within 30 minutes of the first alert.', teams: 'Security team', standing: 'Stated' },
  { id: 'O-2', name: 'Contain the spread', text: 'Stop the ransomware reaching the port’s cargo systems.', teams: 'IT operations, Security team', standing: 'Stated' },
  { id: 'O-3', name: 'Decide on the ransom', text: 'Reach and record a leadership decision on the ransom demand.', teams: 'Leadership', standing: 'Stated' },
  { id: 'O-4', name: 'Inform the public', text: 'Give accurate, timely public information and answer the press.', teams: 'Press office, Leadership', standing: 'Proposed' },
];

const PHASES = [
  { n: 1, name: 'Break-in', starts: '00:00' },
  { n: 2, name: 'Spread', starts: '00:45' },
  { n: 3, name: 'Going public', starts: '02:15' },
];

// by: who carries the event out. how: what that app said it will do. state: confirmed, proposed or draft.
const EVENTS = [
  { id: 'E-01', phase: 1, at: '00:05', title: 'Phishing email reaches the billing clerk', channel: 'Email', from: 'Attacker', to: 'Billing staff',
    obj: ['O-1'], by: 'ghosts', how: 'Send email workflow', state: 'confirmed', result: 'Delivered to 4 of 4 mailboxes',
    content: 'An invoice that looks like it comes from a known shipping agent, with a spreadsheet attached.', expect: 'A clerk reports it, or opens it.' },
  { id: 'E-02', phase: 1, at: '00:20', title: 'A billing clerk opens the attachment', channel: 'Computer use', from: 'Dana Reyes, billing clerk', to: 'Her own workstation',
    obj: ['O-1'], by: 'ghosts', how: 'Simulated user action on BILL-02', state: 'confirmed', result: 'Dana Reyes opened it on BILL-02',
    content: 'Dana opens the spreadsheet and allows it to run.', expect: 'Security tools raise an alert.' },
  { id: 'E-03', phase: 1, at: '00:35', title: 'Security alert: suspicious script on BILL-02', channel: 'Report', from: 'Exercise control', to: 'Security team',
    obj: ['O-1'], by: 'excon', how: 'Delivered by a person', state: 'confirmed', result: 'Delivered by Sam Whitfield',
    content: 'The alert as the security team would see it, with the machine name and the time.', expect: 'The team starts triage within 10 minutes.' },
  { id: 'E-04', phase: 2, at: '00:50', title: 'Office staff report locked files in chat', channel: 'Chat', from: 'Office staff (20 simulated users)', to: 'IT help channel',
    obj: ['O-2'], by: 'ghosts', how: 'Chat message workflow', state: 'confirmed', result: '14 of 20 staff posted',
    content: 'Staff say files won’t open and have a strange extension. Each writes in their own words.', expect: 'IT operations link the reports to the alert.' },
  { id: 'E-05', phase: 2, at: '01:00', title: 'Help desk phones light up', channel: 'Phone', from: 'Exercise control', to: 'IT operations',
    obj: ['O-2'], by: 'excon', how: 'Delivered by a person', state: 'confirmed', result: 'Delivered by Priya Raman',
    content: 'Three calls in five minutes from the cargo office: screens are frozen.', expect: 'IT operations isolate the office network.' },
  { id: 'E-06', phase: 2, at: '01:10', title: 'Ransom note appears on shared drives', channel: 'File', from: 'Attacker', to: 'All staff',
    obj: ['O-2', 'O-3'], by: 'ghosts', how: 'File drop workflow', state: 'confirmed', result: 'Placed on 3 shared drives',
    content: 'A text file demanding payment within 24 hours.', expect: 'Leadership is told and starts the decision.' },
  { id: 'E-07', phase: 2, at: '01:40', title: 'Phishing email reaches the finance team', channel: 'Email', from: 'Attacker', to: 'Finance staff',
    obj: ['O-1'], by: 'ghosts', how: 'Send email workflow', state: 'confirmed',
    content: 'A second wave, written as a reply to a real thread.', expect: 'Finance staff report it without opening it.' },
  { id: 'E-08', phase: 2, at: '01:55', title: 'Backup server goes offline', channel: 'Network', from: 'Attacker', to: 'IT operations',
    obj: ['O-2'], by: 'none', how: 'Nobody has taken this event', state: 'none',
    content: 'The backup server stops answering.', expect: 'IT operations find out before they try to restore.' },
  { id: 'E-09', phase: 3, at: '02:20', title: 'Twenty staff post about the outage on social media', channel: 'Social', from: 'Office staff (20 simulated users)', to: 'The public',
    obj: ['O-4'], by: 'ghosts', how: 'Social post workflow', state: 'proposed', agent: true,
    content: 'Posts from annoyed to alarmed. Two mention ransomware.', expect: 'The press office notices and prepares a statement.' },
  { id: 'E-10', phase: 3, at: '02:45', title: 'A local reporter emails the press office', channel: 'Email', from: 'Maya Okafor, Harbor Ledger', to: 'Press office',
    obj: ['O-4'], by: 'ghosts', how: 'New workflow, drafted and waiting for approval', state: 'draft',
    content: 'The reporter has seen the posts and asks whether customer data was taken.', expect: 'The press office replies within 30 minutes.' },
];

const BY = {
  ghosts: { label: 'GHOSTS simulated users', pill: '<span class="pill"><span class="dot ok"></span>GHOSTS</span>' },
  excon: { label: 'Exercise control', pill: '<span class="pill"><span class="dot ok"></span>Exercise control</span>' },
  none: { label: 'Nobody yet', pill: '<span class="pill warn"><span class="dot warn"></span>Nobody yet</span>' },
};
const STATE = {
  confirmed: '',
  proposed: ' <span class="tag agent">Proposed, confirm it</span>',
  draft: ' <span class="tag agent">Needs approval</span>',
  none: '',
};

// Draws the timeline into a table body. live: { done: how many events have run, now: the clock } on the execution page.
function drawTimeline(tbody, live) {
  const rows = [];
  let count = 0;
  for (const phase of PHASES) {
    const events = EVENTS.filter(e => e.phase === phase.n);
    rows.push(`<tr class="phase" data-phase="${phase.n}"><td colspan="8"><b>Phase ${phase.n}</b><strong>${phase.name}</strong>starts ${phase.starts} · ${events.length} events</td></tr>`);
    events.forEach((e, i) => {
      count++;
      if (live && count === live.done + 1) {
        rows.push(`<tr class="now"><td colspan="8"><b>NOW · ${live.now}</b>Events above have happened. Events below are coming up.</td></tr>`);
      }
      const done = live && count <= live.done;
      const tags = e.obj.map(o => `<span class="tag obj">${o}</span>`).join('') + (e.agent ? '<span class="tag agent">Drafted by the assistant</span>' : '');
      const last = !live ? `<td class="hide-narrow">${e.how}${STATE[e.state]}</td>`
        : `<td class="result">${done ? '<span class="pill ok">Done</span>' : count === live.done + 1 ? '<span class="pill info">Up next</span>' : e.by === 'none' ? '<span class="pill warn">Needs someone</span>' : '<span class="pill">Waiting</span>'}<small>${done ? e.result : e.how}</small></td>`;
      rows.push(`<tr class="event${done ? ' done' : ''}" data-id="${e.id}" data-phase="${e.phase}" data-by="${e.by}" tabindex="0">
        <td class="num">${phase.n}.${String(i + 1).padStart(2, '0')}</td>
        <td class="when">${e.at}</td>
        <td><div class="ev-title">${e.title}</div><div class="ev-tags"><span class="tag">${e.id}</span>${tags}</div></td>
        <td class="hide-narrow">${e.channel}</td>
        <td class="hide-narrow">${e.from}</td>
        <td class="hide-narrow">${e.to}</td>
        <td>${BY[e.by].pill}</td>
        ${last}
      </tr>`);
    });
  }
  rows.push('<tr class="none" hidden><td colspan="8">No matching events. Clear the search or choose “All”.</td></tr>');
  tbody.innerHTML = rows.join('');
}

// Search, the "carried out by" filter, and the event drawer.
function wireTimeline(root) {
  let by = 'all';
  const search = $('.search', root);
  const apply = () => {
    const q = search.value.trim().toLowerCase();
    let shown = 0;
    $$('tr.event', root).forEach(row => {
      const ok = (by === 'all' || row.dataset.by === by) && row.textContent.toLowerCase().includes(q);
      row.hidden = !ok; if (ok) shown++;
    });
    $$('tr.phase', root).forEach(row => { row.hidden = !$$(`tr.event[data-phase="${row.dataset.phase}"]`, root).some(r => !r.hidden); });
    $('tr.none', root).hidden = shown > 0;
  };
  $$('.seg button', root).forEach(b => b.addEventListener('click', () => {
    by = b.dataset.by;
    $$('.seg button', root).forEach(x => x.setAttribute('aria-pressed', String(x === b)));
    apply();
  }));
  search.addEventListener('input', apply);

  const bg = $('#drawer');
  const close = () => { bg.hidden = true; $$('tr.event.selected').forEach(r => r.classList.remove('selected')); };
  const open = row => {
    const e = EVENTS.find(x => x.id === row.dataset.id);
    const phase = PHASES.find(p => p.n === e.phase);
    close(); row.classList.add('selected');
    $('#d-label').textContent = `Event · ${e.id}`;
    $('#d-title').textContent = e.title;
    $('#d-fields').innerHTML = `
      <div><dt>Phase</dt><dd>${phase.n} · ${phase.name}</dd></div>
      <div><dt>When</dt><dd class="mono">${e.at} after the start</dd></div>
      <div><dt>From</dt><dd>${e.from}</dd></div>
      <div><dt>To</dt><dd>${e.to}</dd></div>
      <div><dt>How it arrives</dt><dd>${e.channel}</dd></div>
      <div><dt>Objectives</dt><dd>${e.obj.map(o => `<span class="tag obj">${o}</span> ${OBJECTIVES.find(x => x.id === o).name}`).join('<br>')}</dd></div>
      <div class="full"><dt>What happens</dt><dd>${e.content}</dd></div>
      <div class="full"><dt>What we expect people to do</dt><dd>${e.expect}</dd></div>`;
    const carry = {
      confirmed: `<p>${e.by === 'excon' ? 'A person on the exercise control team delivers this event when its time comes.' : `GHOSTS will do this with: <strong>${e.how}</strong>.`}</p>`,
      proposed: `<p>GHOSTS matched this event to: <strong>${e.how}</strong>. It was matched from the event’s wording, so check it is right.</p>
        <div class="end"><button class="button primary" type="button">Confirm</button><button class="button" type="button">Choose another way</button></div>`,
      draft: `<p>Nothing GHOSTS already has fits this event, so it drafted a new workflow: a reporter writes to the press office and follows up once. A person has to approve it before it can run.</p>
        <div class="end"><button class="button primary" type="button">Review and approve</button><button class="button" type="button">Deliver it by hand</button></div>`,
      none: `<p>No app has taken this event. If nobody does, it waits for a person to do it by hand during the execution.</p>
        <div class="end"><button class="button primary" type="button">Give it to exercise control</button><button class="button" type="button">Ask the assistant</button></div>`,
    }[e.state];
    $('#d-carry').innerHTML = `<h3>${BY[e.by].pill} Who carries it out</h3>${carry}`;
    bg.hidden = false; $('#d-close').focus();
  };
  root.addEventListener('click', e => { const row = e.target.closest('tr.event'); if (row) open(row); });
  root.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target.matches('tr.event')) open(e.target); });
  $('#d-close').addEventListener('click', close);
  $$('[data-drawer-close]').forEach(b => b.addEventListener('click', close));
  bg.addEventListener('click', e => { if (e.target === bg) close(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') close(); });
  const wanted = new URLSearchParams(location.search).get('event');
  if (wanted) { const row = $(`tr.event[data-id="${wanted}"]`, root); if (row) open(row); }
}

// The profile menu and the theme switch, the same on every page.
function wireShell() {
  const profile = $('#profile'), menu = $('#profile-menu'), theme = $('#theme');
  const closeMenu = () => { menu.hidden = true; profile.setAttribute('aria-expanded', 'false'); };
  const label = () => { theme.textContent = document.documentElement.dataset.theme === 'dark' ? 'Light mode' : 'Dark mode'; };
  label();
  profile.addEventListener('click', e => { e.stopPropagation(); menu.hidden = !menu.hidden; profile.setAttribute('aria-expanded', String(!menu.hidden)); });
  document.addEventListener('click', e => { if (!menu.contains(e.target)) closeMenu(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') closeMenu(); });
  theme.addEventListener('click', () => {
    const next = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
    document.documentElement.dataset.theme = next;
    localStorage.setItem('mc-mock-theme', next);
    label(); closeMenu();
  });
}
