import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { forkJoin, of, catchError } from 'rxjs';
import { GraySpaceStatus } from '../../core/models/grayspace.model';
import { ExecutionChange, ExecutionPreview, ExecutionView, ScenarioTimeline } from '../../core/models/execution.model';
import { BuilderApiService, errorCode, errorMessage } from '../../core/services/builder-api.service';
import { DialogComponent } from '../components/dialog/dialog.component';
import { AnswerValue, TimelineEvent } from '../../core/models/builder.model';
import { carrierName, carriers, eventsOf, offsetSeconds, offsetText, wontCarryOut } from './execution-labels';

/** The scenario to execute, as the home page's list and the scenario's head both know it. */
export interface ExecuteTarget {
  id: number;
  name: string;
  scenarioTypeId: string;
  scenarioTypeVersion: string;
}

interface Check {
  tone: 'ok' | 'warn' | 'bad';
  title: string;
  detail?: string;
  /** A link to put it right, on the scenario's page. */
  fix?: { label: string; page: string };
}

/** How many changes are listed before the rest fold away. */
const FOLD_AT = 5;

/**
 * Execute: names the execution and shows, before it exists, what it would be made from: what a check stops, what each
 * stage of the scenario still lacks (the ones not open yet too), its network, who carries out the events, and what
 * changed since the last execution, or, before the first, everything recorded since the scenario was created. What
 * was recorded through the assistant is marked, and a long list folds. A change to the timeline says, event by event,
 * which fields changed and from what to what, since an event's title alone often stays the same. Creating it sends back the preview's basedOn,
 * which says which scenario the person was shown, so one made after anything changed again is refused and this is
 * read again; without a preview there is nothing to send, and nothing is created. It makes the execution's own record and, with a network, starts building that network; its clock starts on
 * the execution's page.
 */
@Component({
  selector: 'app-execute-dialog',
  standalone: true,
  imports: [DatePipe, NgTemplateOutlet, RouterLink, DialogComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-dialog labelledBy="execute-title" (closed)="dismiss()">
      <h2 id="execute-title">Execute {{ scenario().name }}?</h2>
      <p class="lede">
        This creates a new execution of the scenario, with its own record.
        @if (network() === true) { Its network is built first; you start the clock once the network is live. }
        @else { You start its clock when everyone is ready, and can pause or end it at any time. }
      </p>
      <form (submit)="$event.preventDefault(); create()">
        <label for="execute-name">Name this execution</label>
        <input class="sb-field" id="execute-name" name="name" placeholder="For example, December cohort" [value]="name()"
          (input)="name.set($any($event.target).value)" />

        <span class="field-label">Before you start</span>
        @if (checks(); as list) {
          <ul class="sb-checks" aria-label="Before you start">
            @for (check of list; track check.title) {
              <li [attr.data-tone]="check.tone">
                <span class="sb-dot" [class]="check.tone"></span>
                <div>
                  {{ check.title }}
                  @if (check.detail || check.fix) {
                    <small>{{ check.detail ? check.detail + ' ' : '' }}@if (!busy() && check.fix; as fix) { <a [routerLink]="['/scenarios', scenario().id, fix.page]" (click)="dismiss()">{{ fix.label }}</a> }</small>
                  }
                </div>
              </li>
            }
          </ul>
        } @else {
          <p class="lede" role="status">Checking what is ready…</p>
        }

        @if (changes(); as changed) {
          <span class="field-label">{{ changed.heading }}</span>
          @if (changed.agent) {
            <p class="lede" data-testid="execute-agent-count">{{ changed.agent }} of {{ changed.list.length }} {{ changed.agent === 1 ? 'was' : 'were' }} recorded through the assistant, and {{ changed.agent === 1 ? 'is' : 'are' }} marked.</p>
          }
          <ul class="sb-checks" data-testid="execute-changes" [attr.aria-label]="changed.heading">
            @for (change of changed.first; track change.target) {
              <ng-container [ngTemplateOutlet]="row" [ngTemplateOutletContext]="{ $implicit: change }" />
            }
            @if (changed.network) {
              <li><div>The network<small>Its enclave was edited.</small></div></li>
            }
          </ul>
          @if (changed.rest.length) {
            <details data-testid="execute-more-changes">
              <summary>{{ changed.rest.length }} more</summary>
              <ul class="sb-checks" [attr.aria-label]="'More: ' + changed.heading">
                @for (change of changed.rest; track change.target) {
                  <ng-container [ngTemplateOutlet]="row" [ngTemplateOutletContext]="{ $implicit: change }" />
                }
              </ul>
            </details>
          }
        }
        <ng-template #row let-change>
          <li [attr.data-via]="change.via">
            <div>
              {{ change.label }} @if (change.via === 'agent') { <span class="sb-tag agent">Through the assistant</span> }
              @if (change.before !== null) { <small>Was: {{ change.before }}</small> }
              <small>{{ change.before === null ? 'Answer' : 'Now' }}: {{ change.after }}</small>
              @for (line of change.events.slice(0, foldAt); track $index) { <small data-testid="execute-event-change">{{ line }}</small> }
              @if (change.events.length > foldAt) {
                <details>
                  <summary>{{ change.events.length - foldAt }} more event{{ change.events.length - foldAt === 1 ? '' : 's' }}</summary>
                  @for (line of change.events.slice(foldAt); track $index) { <small data-testid="execute-event-change">{{ line }}</small> }
                </details>
              }
              <small>{{ change.by }}, {{ change.time | date: 'MMM d, HH:mm' }}</small>
            </div>
          </li>
        </ng-template>

        @if (error(); as e) {
          <p class="error" role="alert">{{ e }}</p>
        }
        <div class="end">
          <button class="sb-button ghost" type="button" [disabled]="busy()" (click)="dismiss()">Cancel</button>
          <button class="sb-button primary" type="submit" [disabled]="busy() || blocked()">{{ busy() ? 'Creating the execution…' : 'Create the execution' }}</button>
        </div>
      </form>
    </app-dialog>`
})
export class ExecuteDialogComponent implements OnInit {
  private readonly api = inject(BuilderApiService);
  private readonly router = inject(Router);

  readonly scenario = input.required<ExecuteTarget>();
  readonly closed = output<void>();
  readonly created = output<ExecutionView>();

  protected readonly foldAt = FOLD_AT;
  protected readonly name = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  /** Whether the scenario's type builds a network; null until read. */
  protected readonly network = signal<boolean | null>(null);
  private readonly grayspace = signal<GraySpaceStatus | null>(null);
  private readonly timeline = signal<ScenarioTimeline | null>(null);
  private readonly timelineProblem = signal<string | null>(null);
  private readonly preview = signal<ExecutionPreview | null>(null);
  private readonly previewProblem = signal<string | null>(null);
  private readonly loaded = signal(false);

  /**
   * What changed since the last execution, answer by answer, or, before the first, everything recorded since the
   * scenario was created; null when there is nothing to list. The first few are shown and the rest fold away; how many
   * were recorded through the assistant is counted, and each of those is marked.
   */
  protected readonly changes = computed(() => {
    const preview = this.preview();
    if (!this.loaded() || !preview || (!preview.changes.length && !preview.networkChanged)) {
      return null;
    }
    const list = preview.changes.map(c => ({
      target: c.target, label: changeLabel(c), via: c.via, before: c.before === null || c.before === undefined ? null : shortValue(c.before),
      after: shortValue(c.after), events: eventChanges(c.before, c.after), by: c.via === 'agent' ? `The assistant, for ${c.by}` : c.by, time: c.time
    }));
    return {
      heading: preview.previous ? `Changed since ${preview.previous.name}` : 'Recorded since the scenario was created',
      network: preview.networkChanged,
      agent: list.filter(c => c.via === 'agent').length,
      list,
      first: list.slice(0, FOLD_AT),
      rest: list.slice(FOLD_AT)
    };
  });

  protected readonly checks = computed<Check[] | null>(() => {
    if (!this.loaded()) {
      return null;
    }
    const list: Check[] = [];
    const preview = this.preview();
    if (preview && preview.basedOn != null) {
      for (const stop of preview.stops) {
        list.push({ tone: 'bad', title: stop.message, detail: 'A check stops the execution until this is put right.' });
      }
      // Every stage, the ones not open yet too: a line a stage, so nobody executes without being told what is unanswered.
      if (preview.lacks.length) {
        const stages = (preview.lacksByStage ?? []).map(s => `${s.title}: ${lacking(s.questions, s.drafts)}`);
        const questions = preview.lacks.filter(f => f.code === 'QUESTION_OPEN').length;
        list.push({ tone: 'warn', title: 'The scenario is still being built',
          detail: `${stages.length ? stages.join('. ') : lacking(questions, preview.lacks.length - questions)}. It can be executed as it is.`,
          fix: { label: 'Open the questions', page: 'questions' } });
      }
      for (const warning of preview.warnings) {
        list.push({ tone: 'warn', title: warning.message });
      }
      const changed = preview.changes.length + (preview.networkChanged ? 1 : 0);
      list.push({ tone: 'ok', title: `It will be version ${preview.version}`,
        detail: !preview.previous ? (changed ? 'The scenario’s first execution. What was recorded so far is listed below.' : 'The scenario’s first execution.')
          : changed ? `${changed} change${changed === 1 ? '' : 's'} since ${preview.previous.name}, listed below.`
          : `Nothing has changed since ${preview.previous.name}.` });
    } else {
      // Nothing to send back as basedOn: the API refuses an execution of a scenario nobody was shown.
      list.push({ tone: 'bad', title: 'What it would be made from couldn’t be read', detail: `${this.previewProblem() ?? ''} Close this and try again.`.trim() });
    }
    if (this.network() === true) {
      const gs = this.grayspace();
      list.push(gs?.connected
        ? { tone: 'ok', title: 'A network is built for this execution', detail: 'GraySpace builds it in a deployment of its own. The clock can start once it is live.' }
        : { tone: 'bad', title: 'GraySpace isn’t connected', detail: 'This scenario needs a network. An administrator connects GraySpace first.' });
    } else if (this.network() === false) {
      list.push({ tone: 'ok', title: 'No network needed' });
    }
    const timeline = this.timeline();
    if (timeline) {
      const events = timeline.phases.flatMap(p => p.events);
      const counts = timeline.counts;
      if (!events.length) {
        list.push({ tone: 'warn', title: 'The timeline has no events', detail: 'Nothing will happen on the clock until you add some.', fix: { label: 'Open the timeline', page: 'timeline' } });
      } else {
        if (counts.assigned) {
          const by = carriers(events).filter(c => c.by).map(c => `${carrierName(c.by, true)}: ${c.count}`).join('. ');
          list.push({ tone: 'ok', title: `${counts.assigned} event${counts.assigned === 1 ? ' has' : 's have'} someone to carry ${counts.assigned === 1 ? 'it' : 'them'} out`, detail: by ? `${by}.` : undefined });
        }
        if (counts.unassigned) {
          const nobody = events.filter(e => !e.assignments.length);
          const detail = counts.unassigned === 1
            ? `“${nobody[0]?.title}” will wait for a person to do it by hand.`
            : 'They will wait for a person to do them by hand.';
          list.push({ tone: 'warn', title: `${counts.unassigned} event${counts.unassigned === 1 ? ' has' : 's have'} nobody to carry ${counts.unassigned === 1 ? 'it' : 'them'} out`,
            detail, fix: { label: counts.unassigned === 1 ? 'Assign it first' : 'Assign them first', page: 'timeline' } });
        }
        // An app that says it won't carry an event out (needs approval, with nothing drafted) isn't waiting to be confirmed.
        const refused = events.filter(e => e.assignments.length && e.assignments.every(wontCarryOut)).length;
        const waiting = events.filter(e => e.assignments.some(a => a.state !== 'confirmed' && !wontCarryOut(a))).length;
        if (refused) {
          list.push({ tone: 'warn', title: `${refused} event${refused === 1 ? '' : 's'} will not be carried out as things stand`,
            detail: 'The app that would carry ' + (refused === 1 ? 'it' : 'them') + ' out says why on the timeline.', fix: { label: refused === 1 ? 'Review it' : 'Review them', page: 'timeline' } });
        }
        if (waiting) {
          list.push({ tone: 'warn', title: `${waiting} event${waiting === 1 ? ' waits' : 's wait'} for a person to confirm who carries ${waiting === 1 ? 'it' : 'them'} out`,
            fix: { label: 'Review them', page: 'timeline' } });
        }
      }
      if (timeline.unavailable) {
        list.push({ tone: 'warn', title: 'Chronicle didn’t answer', detail: `Who carries out each event isn’t known just now. ${timeline.unavailable}` });
      }
    } else if (this.timelineProblem()) {
      list.push({ tone: 'warn', title: 'The timeline couldn’t be read', detail: this.timelineProblem()! });
    }
    return list;
  });

  /** Nothing read yet, a check that stops, or a network without GraySpace: there is nothing to create, or the API would refuse it. */
  protected readonly blocked = computed(() => this.checks()?.some(c => c.tone === 'bad') ?? true);

  ngOnInit(): void {
    this.load();
  }

  /** Reads what the execution would be made from; again when the scenario changed while the dialog was open. */
  private load(): void {
    const s = this.scenario();
    this.loaded.set(false);
    this.previewProblem.set(null);
    this.timelineProblem.set(null);
    forkJoin({
      scenarioType: this.api.getScenarioType(s.scenarioTypeId, s.scenarioTypeVersion).pipe(catchError(() => of(null))),
      preview: this.api.getExecutionPreview(s.id).pipe(catchError(e => {
        this.previewProblem.set(errorMessage(e));
        return of(null);
      })),
      timeline: this.api.getTimeline(s.id).pipe(catchError(e => {
        this.timelineProblem.set(errorMessage(e));
        return of(null);
      }))
    }).subscribe(({ scenarioType, preview, timeline }) => {
      this.preview.set(preview);
      this.timeline.set(timeline);
      const network = scenarioType ? !!scenarioType.topology : null;
      this.network.set(network);
      if (network) {
        this.api.getGraySpace().pipe(catchError(() => of({ connected: false } as GraySpaceStatus))).subscribe(g => {
          this.grayspace.set(g);
          this.loaded.set(true);
        });
      } else {
        this.loaded.set(true);
      }
    });
  }

  /** Closes the dialog, unless the execution is being created: that can't be taken back, so it stays until it answers. */
  protected dismiss(): void {
    if (!this.busy()) {
      this.closed.emit();
    }
  }

  protected create(): void {
    if (this.busy() || this.blocked()) {
      return;
    }
    const s = this.scenario();
    const basedOn = this.preview()?.basedOn;
    if (basedOn == null) {
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    this.api.createExecution(s.id, this.name().trim(), basedOn).subscribe({
      next: execution => {
        this.busy.set(false);
        this.created.emit(execution);
        this.router.navigate(['/scenarios', s.id, 'executions', execution.id]);
      },
      error: e => {
        this.busy.set(false);
        const code = errorCode(e);
        // The scenario changed while this was open, a check stops it now, or its Chronicle record has something new to
        // show: show what there is, and let them decide again.
        this.error.set(code === 'VERSION_CHANGED' ? 'The scenario changed while this was open. Look again at what it would be made from, then create the execution.' : errorMessage(e));
        if (code === 'VERSION_CHANGED' || code === 'CHECKS_STOPPED' || code === 'RECORD_CHANGED') {
          this.load();
        }
      }
    });
  }
}

/** "3 questions open, 1 draft not written". */
function lacking(questions: number, drafts: number): string {
  return [
    questions ? `${questions} question${questions === 1 ? '' : 's'} open` : '',
    drafts ? `${drafts} draft${drafts === 1 ? '' : 's'} not written` : ''
  ].filter(Boolean).join(', ');
}

/** A change's name: its question's label, or what else it was. */
function changeLabel(change: ExecutionChange): string {
  return change.type === 'update' ? 'The scenario type’s version' : change.label;
}

/** An answer in a line: text as it is, a list as its items (an event by its title), cut short. */
function shortValue(value: unknown): string {
  if (value === null || value === undefined) {
    return 'Not answered';
  }
  const text = Array.isArray(value)
    ? value.map(item => typeof item === 'object' && item !== null ? String((item as { title?: unknown }).title ?? '') : String(item)).filter(Boolean).join('; ')
    : String(value);
  return text.length > 160 ? `${text.slice(0, 157)}…` : text;
}

/** The fields of an event the dialog compares, as the event's editor names them. */
const EVENT_FIELDS: { key: keyof TimelineEvent; label: string }[] = [
  { key: 'title', label: 'Title' }, { key: 'phase', label: 'Phase' }, { key: 'offset', label: 'When' },
  { key: 'channel', label: 'How it arrives' }, { key: 'from', label: 'From' }, { key: 'to', label: 'To' },
  { key: 'content', label: 'What happens' }, { key: 'expectedResponse', label: 'What we expect people to do' },
  { key: 'objectiveIds', label: 'Objectives' }
];

/**
 * What changed in a timeline, a line an event: "Help desk calls. When: 00:10 → 02:00. What happens: … → …", or that
 * it was added or removed. An event is the same one by its id, or by its title where it has none. Empty when the
 * answer isn't events, or had no value before.
 */
function eventChanges(before: unknown, after: unknown): string[] {
  const isEvents = (v: unknown) => Array.isArray(v) && v.some(item => typeof item === 'object' && item !== null);
  if (!Array.isArray(before) || !Array.isArray(after) || !(isEvents(before) || isEvents(after))) {
    return [];
  }
  const was = eventsOf(before as AnswerValue);
  const now = eventsOf(after as AnswerValue);
  const same = (a: TimelineEvent, b: TimelineEvent) => a.id || b.id ? a.id === b.id : a.title === b.title;
  const lines: string[] = [];
  for (const old of was) {
    const event = now.find(e => same(old, e));
    if (!event) {
      lines.push(`${old.title}. Removed.`);
      continue;
    }
    // Compared whole, then cut for showing: a change far into a long text is still a change.
    const fields = EVENT_FIELDS
      .map(f => ({ label: f.label, old: fieldText(old, f.key), now: fieldText(event, f.key) }))
      .filter(f => f.old !== f.now)
      .map(f => {
        const [from, to] = cutAround(f.old, f.now);
        return `${f.label}: ${from} → ${to}${/[.!?…]$/.test(to) ? '' : '.'}`;
      });
    if (fields.length) {
      lines.push(`${old.title}. ${fields.join(' ')}`);
    }
  }
  for (const event of now.filter(e => !was.some(old => same(old, e)))) {
    lines.push(`${event.title}. Added${event.offset ? `, at ${fieldText(event, 'offset')}` : ''}.`);
  }
  return lines;
}

/**
 * One field of an event as text, whole: a list joined, "none" when empty. A time is shown as the timeline shows it,
 * with its fraction of a second when it has one, so two times that differ never read the same.
 */
function fieldText(event: TimelineEvent, key: keyof TimelineEvent): string {
  const value = event[key];
  if (key === 'offset' && typeof value === 'string' && value) {
    const seconds = offsetSeconds(value);
    return seconds !== null && !Number.isInteger(seconds) ? value : offsetText(value);
  }
  return (Array.isArray(value) ? value.join(', ') : value ?? '').trim() || 'none';
}

/** How much of a field's text a line shows, and how much of what the two have in common comes before the difference. */
const FIELD_SHOWN = 80;
const FIELD_LEAD = 20;

/**
 * Two differing texts cut to a line each. Short ones are shown whole. Long ones are both cut from the same place, a
 * few words before where they first differ, so what changed is in view however long the text they share.
 */
function cutAround(old: string, now: string): [string, string] {
  let differs = 0;
  while (differs < old.length && old[differs] === now[differs]) {
    differs++;
  }
  const start = differs <= FIELD_SHOWN / 2 ? 0 : differs - FIELD_LEAD;
  const cut = (text: string) => text.length <= FIELD_SHOWN ? text
    : `${start ? '…' : ''}${text.slice(start, start + FIELD_SHOWN).trim()}${start + FIELD_SHOWN < text.length ? '…' : ''}`;
  return [cut(old), cut(now)];
}
