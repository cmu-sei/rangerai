import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { forkJoin, of, catchError } from 'rxjs';
import { GraySpaceStatus } from '../../core/models/grayspace.model';
import { ExecutionView, ScenarioTimeline } from '../../core/models/execution.model';
import { BuilderApiService, errorMessage } from '../../core/services/builder-api.service';
import { DialogComponent } from '../components/dialog/dialog.component';
import { carrierName, carriers } from './execution-labels';

/** The scenario to execute, as the home page's list and the scenario's head both know it. */
export interface ExecuteTarget {
  id: number;
  name: string;
  scenarioTypeId: string;
  scenarioTypeVersion: string;
  releasedVersion?: number;
  released?: string;
  changedSinceRelease?: boolean;
  /** The last release didn't finish, so nothing executes until one does. */
  releaseIncomplete?: boolean;
}

interface Check {
  tone: 'ok' | 'warn' | 'bad';
  title: string;
  detail?: string;
  /** A link to put it right, on the scenario's page. */
  fix?: { label: string; page: string };
}

/**
 * Execute: names the execution and shows, before it exists, what is ready and what isn't: the version it runs, its
 * network, and who carries out the events. Creating it makes the execution's own record and, with a network, starts
 * building that network; its clock starts on the execution's page.
 */
@Component({
  selector: 'app-execute-dialog',
  standalone: true,
  imports: [RouterLink, DialogComponent],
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

  protected readonly name = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  /** Whether the scenario's type builds a network; null until read. */
  protected readonly network = signal<boolean | null>(null);
  private readonly grayspace = signal<GraySpaceStatus | null>(null);
  private readonly timeline = signal<ScenarioTimeline | null>(null);
  private readonly timelineProblem = signal<string | null>(null);
  private readonly loaded = signal(false);

  protected readonly checks = computed<Check[] | null>(() => {
    if (!this.loaded()) {
      return null;
    }
    const s = this.scenario();
    const list: Check[] = [];
    if (s.releasedVersion && s.releaseIncomplete) {
      list.push({ tone: 'bad', title: 'The last release didn’t finish', detail: 'Its record in Chronicle may hold only part of it. Its owner releases it again first.' });
    } else if (s.releasedVersion) {
      list.push(s.changedSinceRelease
        ? { tone: 'warn', title: `It runs version ${s.releasedVersion}`, detail: `The scenario changed after version ${s.releasedVersion} was released. Release it again to include the changes.` }
        : { tone: 'ok', title: `It runs version ${s.releasedVersion}`, detail: s.released ? `Released ${new DatePipe('en-US').transform(s.released, 'MMM d, HH:mm')}.` : undefined });
    } else {
      list.push({ tone: 'bad', title: 'The scenario isn’t ready to execute', detail: 'Its owner releases it first.' });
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
        const waiting = counts.proposed + counts.needsApproval;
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

  /** Nothing to execute without a release, or a network without GraySpace: the API would refuse it. */
  protected readonly blocked = computed(() => (this.checks() ?? []).some(c => c.tone === 'bad'));

  ngOnInit(): void {
    const s = this.scenario();
    forkJoin({
      scenarioType: this.api.getScenarioType(s.scenarioTypeId, s.scenarioTypeVersion).pipe(catchError(() => of(null))),
      timeline: this.api.getTimeline(s.id).pipe(catchError(e => {
        this.timelineProblem.set(errorMessage(e));
        return of(null);
      }))
    }).subscribe(({ scenarioType, timeline }) => {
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
    this.busy.set(true);
    this.error.set(null);
    this.api.createExecution(s.id, this.name().trim()).subscribe({
      next: execution => {
        this.busy.set(false);
        this.created.emit(execution);
        this.router.navigate(['/scenarios', s.id, 'executions', execution.id]);
      },
      error: e => {
        this.busy.set(false);
        this.error.set(errorMessage(e));
      }
    });
  }
}
