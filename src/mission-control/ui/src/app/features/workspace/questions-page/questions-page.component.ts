import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { AnswerValue, checkFindings, Finding } from '../../../core/models/builder.model';
import { LegendComponent } from '../../../shared/help/legend/legend.component';
import { TermTextComponent } from '../../../shared/help/term-text/term-text.component';
import { GatePanelComponent } from '../gate-panel/gate-panel.component';
import { WorkspaceStore } from '../workspace.store';
import { QuestionRowComponent } from './question-row/question-row.component';

/** The spine of the workspace: the selected stage's questions as a ledger, with its gate on top. */
@Component({
  selector: 'app-questions-page',
  standalone: true,
  imports: [MatSnackBarModule, QuestionRowComponent, GatePanelComponent, LegendComponent, TermTextComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './questions-page.component.html',
  styleUrls: ['./questions-page.component.scss']
})
export class QuestionsPageComponent {
  protected readonly store = inject(WorkspaceStore);
  private readonly api = inject(BuilderApiService);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly stage = computed(() => this.store.scenarioType()?.stages.find(s => s.number === this.store.selectedStage()) ?? null);
  protected readonly answeredCount = computed(() => {
    const stage = this.stage();
    return stage ? stage.questions.filter(q => this.store.answers().has(q.id)).length : 0;
  });

  /** The scenario's organizations by name ("Harrow Port Authority: friendly" is Harrow Port Authority), for a people answer's employers. */
  protected readonly organizations = computed(() => {
    const value = this.store.answer('organizations')?.value;
    return (Array.isArray(value) ? value : []).filter((v): v is string => typeof v === 'string').map(v => v.split(':')[0].trim()).filter(v => v.length > 0);
  });

  protected save(questionId: string, value: AnswerValue): void {
    this.api.answer(this.store.scenarioId(), questionId, value).subscribe({
      next: () => this.store.refresh(),
      error: e => this.snackBar.open(errorMessage(e), 'Close')
    });
  }

  /** What the checks found, by the question whose answer it is in. They are the designers': a participant is shown none. */
  protected readonly findings = computed(() => {
    const byQuestion = new Map<string, Finding[]>();
    for (const finding of this.store.asParticipant() ? [] : checkFindings(this.store.progress()?.gate)) {
      if (finding.questionId) {
        byQuestion.set(finding.questionId, [...(byQuestion.get(finding.questionId) ?? []), finding]);
      }
    }
    return byQuestion;
  });

  protected readonly questions = computed(() => this.store.scenarioType()?.stages.flatMap(s => s.questions) ?? []);

  protected notApplicable(questionId: string, reason: string): void {
    this.api.notApplicable(this.store.scenarioId(), questionId, reason).subscribe({
      next: () => this.store.refresh(),
      error: e => this.snackBar.open(errorMessage(e), 'Close')
    });
  }

  protected advance(): void {
    this.api.advance(this.store.scenarioId()).subscribe({
      next: () => this.store.refresh(),
      error: e => this.snackBar.open(errorMessage(e), 'Close')
    });
  }
}
