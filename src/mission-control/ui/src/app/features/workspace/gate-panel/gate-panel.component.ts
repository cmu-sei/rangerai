import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { checkFindings, Finding, Gate, ScenarioTypeQuestion } from '../../../core/models/builder.model';
import { spaced } from '../../../shared/labels/question-label';

/**
 * What stands between the open stage and the next one, and the owner's next step when there is one. Under it, what
 * the scenario checks found in every answer so far: a stop keeps the scenario from being executed, never a stage from
 * closing.
 */
@Component({
  selector: 'app-gate-panel',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './gate-panel.component.html',
  styleUrls: ['./gate-panel.component.scss']
})
export class GatePanelComponent {
  readonly gate = input.required<Gate>();
  readonly lastStage = input(false);
  /** Only owners and editors open the next stage. */
  readonly canAdvance = input(true);
  readonly advance = output<void>();

  /** Open questions are counted, not listed: each one is already a row below. */
  protected readonly openCount = computed(() => this.gate().findings.filter(f => f.code === 'QUESTION_OPEN').length);

  /** What no row shows: a draft that isn't written. */
  protected readonly otherFindings = computed(() => this.gate().findings.filter(f => f.code === 'DRAFT_MISSING'));

  /** The scenario type's questions, to name each finding's answer by its label. */
  readonly questions = input<ScenarioTypeQuestion[]>([]);

  protected readonly checks = computed(() => checkFindings(this.gate()));
  protected readonly stops = computed(() => this.checks().filter(f => f.severity === 'stop').length);
  protected readonly warnings = computed(() => this.checks().length - this.stops());

  private readonly labels = computed(() => new Map(this.questions().map(q => [q.id, q.label ?? spaced(q.id)] as const)));

  /** "Attack Techniques, item 2": the answer a finding is about, as the ledger names it. */
  protected where(finding: Finding): string {
    if (!finding.questionId) {
      return '';
    }
    const label = this.labels().get(finding.questionId) ?? spaced(finding.questionId);
    return finding.item === null || finding.item === undefined ? label : `${label}, item ${finding.item + 1}`;
  }
}
