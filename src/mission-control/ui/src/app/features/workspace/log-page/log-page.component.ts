import { ChangeDetectionStrategy, Component, effect, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { catchError, of } from 'rxjs';
import { LogEntry, ModelUse } from '../../../core/models/builder.model';
import { ModelUseComponent } from '../../../shared/model-use/model-use.component';
import { labelFor } from '../../../shared/labels/question-label';
import { WorkspaceStore } from '../workspace.store';

/** The decision log: every answer, draft and proposal, and who made it; and, under it, what the model was used for. */
@Component({
  selector: 'app-log-page',
  standalone: true,
  imports: [DatePipe, ModelUseComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './log-page.component.html',
  styleUrls: ['./log-page.component.scss']
})
export class LogPageComponent {
  private readonly store = inject(WorkspaceStore);
  private readonly api = inject(BuilderApiService);

  protected readonly entries = signal<LogEntry[]>([]);
  /** Null until it has loaded, and when it can't be: the section is left out, and the log still shows. */
  protected readonly modelUse = signal<ModelUse | null>(null);

  protected label(target: string): string {
    return labelFor(target, this.store.scenarioType());
  }

  protected show(value: unknown): string {
    return Array.isArray(value) ? value.join('; ') : String(value);
  }

  constructor() {
    effect(() => {
      this.store.progress();
      const id = this.store.scenarioId();
      if (id) {
        this.api.getLog(id).subscribe(entries => this.entries.set([...entries].reverse()));
        this.api.getModelUse(id).pipe(catchError(() => of(null))).subscribe(use => this.modelUse.set(use));
      }
    });
  }
}
