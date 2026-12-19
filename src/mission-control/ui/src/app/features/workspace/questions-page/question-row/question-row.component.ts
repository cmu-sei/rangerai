import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { AnsweredView, AnswerValue, Finding, PeopleAnswer, ScenarioTypeQuestion } from '../../../../core/models/builder.model';
import { PeopleAnswerComponent, peopleOf, unnamedRows } from '../people-answer/people-answer.component';
import { eventsOf, itemText, offsetText } from '../../../../shared/execution/execution-labels';
import { spaced } from '../../../../shared/labels/question-label';
import { CitationsComponent } from '../../../../shared/citations/citations.component';
import { TermTextComponent } from '../../../../shared/help/term-text/term-text.component';

/**
 * One design question as a ledger row: its short label and full text, its answer, and who gave it.
 * The mark in the margin is the provenance: filled cobalt for stated, violet for proposed by the
 * agent, a hollow ring for open. Editing opens in place, with the recommended answer one click away. The timeline (an
 * events answer) is shown here and edited on the Timeline page, so there is one place its events change. A question
 * that doesn't apply to the scenario is recorded so, with the reason, and shown as "Doesn't apply". What the scenario
 * checks found in the answer is listed under it, and so are the passages of the sources it cites, as chips that open.
 */
@Component({
  selector: 'app-question-row',
  standalone: true,
  imports: [CitationsComponent, DatePipe, PeopleAnswerComponent, RouterLink, TermTextComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './question-row.component.html',
  styleUrls: ['./question-row.component.scss']
})
export class QuestionRowComponent {
  readonly question = input.required<ScenarioTypeQuestion>();
  readonly answer = input<AnsweredView | undefined>();
  /** False for a stage that isn't open: its questions can't be answered yet. */
  readonly editable = input(true);
  readonly save = output<AnswerValue>();
  /** The person says the question doesn't apply to this scenario; the value is the reason. */
  readonly notApplicable = output<string>();
  /** What the scenario checks found in this answer. */
  readonly findings = input<Finding[]>([]);
  /** The scenario, to open the passages the answer cites. */
  readonly scenarioId = input(0);
  /** The scenario's organizations, by name, for a people answer to pick an employer from. */
  readonly organizations = input<string[]>([]);

  protected readonly editing = signal(false);
  /** The editor is asking why the question doesn't apply. */
  protected readonly dismissing = signal(false);
  protected readonly reason = signal('');
  protected readonly draft = signal('');
  /** A people answer as it is being edited. */
  protected readonly peopleDraft = signal<PeopleAnswer>({ groups: [], named: [] });
  protected readonly whyShown = signal(false);

  protected readonly status = computed(() => {
    const a = this.answer();
    if (!a) {
      return 'open';
    }
    return a.who === 'proposed' && a.via === 'agent' ? 'proposed by agent' : 'answered';
  });

  protected readonly label = computed(() => this.question().label ?? spaced(this.question().id));

  protected readonly shown = computed(() => {
    const value = this.answer()?.value;
    return (Array.isArray(value) ? value : value === undefined ? [] : [value]).map(itemText);
  });

  /** The timeline's events, each with its time: its own page edits them. */
  protected readonly events = computed(() => this.question().answer === 'events' ? eventsOf(this.answer()?.value) : []);
  protected readonly offsetText = offsetText;

  protected edit(): void {
    const value = this.answer()?.value;
    const options = this.question().options ?? [];
    this.peopleDraft.set(peopleOf(value));
    this.draft.set(Array.isArray(value) ? value.map(itemText).join('\n') : typeof value === 'string' ? value : this.question().answer === 'choice' ? options[0] ?? '' : '');
    this.dismissing.set(false);
    this.reason.set(this.answer()?.notApplicable ? this.answer()?.reason ?? '' : '');
    this.editing.set(true);
  }

  /** "item 2" for a finding about one item of a list. */
  protected place(finding: Finding): string {
    return finding.item === null || finding.item === undefined ? '' : `Item ${finding.item + 1}: `;
  }

  protected reasonTyped(event: Event): void {
    this.reason.set((event.target as HTMLTextAreaElement).value);
  }

  protected submitNotApplicable(): void {
    const reason = this.reason().trim();
    if (!reason) {
      return;
    }
    this.notApplicable.emit(reason);
    this.editing.set(false);
  }

  protected submit(): void {
    if (this.question().answer === 'people') {
      // Rows left empty are nobody; a group needs its name and a person theirs.
      const people = this.peopleDraft();
      // A row that says something and has no name is not dropped without a word: the editor asks for its name.
      if (unnamedRows(people)) {
        return;
      }
      const value: PeopleAnswer = {
        ...people,
        groups: people.groups.filter(g => g.name.trim()).map(g => ({ ...g, name: g.name.trim() })),
        named: people.named.filter(n => n.name.trim()).map(n => ({ ...n, name: n.name.trim() }))
      };
      if (value.groups.length === 0 && value.named.length === 0 && !value.unstructured) {
        return;
      }
      this.save.emit(value);
      this.editing.set(false);
      return;
    }
    this.emit(this.question().answer === 'list' ? this.draft().split('\n') : this.draft());
  }

  protected useRecommended(): void {
    const recommended = this.question().recommended ?? '';
    this.emit(this.question().answer === 'list' ? recommended.split(';') : recommended);
  }

  protected cancel(): void {
    this.editing.set(false);
  }

  protected typed(event: Event): void {
    this.draft.set((event.target as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement).value);
  }

  private emit(raw: string | string[]): void {
    const value: AnswerValue = Array.isArray(raw) ? raw.map(s => s.trim()).filter(s => s.length > 0) : raw.trim();
    if (value.length === 0) {
      return;
    }
    this.save.emit(value);
    this.editing.set(false);
  }
}
