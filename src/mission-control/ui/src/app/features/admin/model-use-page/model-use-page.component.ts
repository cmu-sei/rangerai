import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ModelUse } from '../../../core/models/builder.model';
import { AdminApiService } from '../../../core/services/admin-api.service';
import { errorMessage } from '../../../core/services/builder-api.service';
import { TopBarComponent } from '../../../shared/components/top-bar/top-bar.component';
import { ModelUseComponent } from '../../../shared/model-use/model-use.component';
import { AdminNavComponent } from '../admin-nav/admin-nav.component';

/** Admin › Model Use — every model call added up: all scenarios', and those made for none, such as drafting a scenario type. */
@Component({
  selector: 'app-model-use-page',
  standalone: true,
  imports: [TopBarComponent, AdminNavComponent, ModelUseComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-top-bar crumb="Admin"><app-admin-nav /></app-top-bar>

    <section class="sheet">
      <header class="head">
        <h1>Model Use</h1>
        <p class="sub">
          Every model call across all scenarios, and those made for none, such as drafting a scenario type, as the model's provider counted them.
          A scenario's own is on its Log page.
        </p>
      </header>

      @if (error(); as error) {
        <p class="error" role="alert">{{ error }}</p>
      }
      @if (use(); as use) {
        <app-model-use [use]="use" />
      }
    </section>`,
  styles: [`
    :host { display: block; height: 100%; overflow: auto; }
    .sheet { max-width: 1400px; margin: 32px auto; padding: 0 24px; }
    .head { margin-bottom: 16px; }
    h1 { font-size: 22px; }
    .sub { margin: 4px 0 0; color: var(--sb-muted); }
    .error { color: var(--sb-error); }
  `]
})
export class ModelUsePageComponent implements OnInit {
  private readonly admin = inject(AdminApiService);

  protected readonly use = signal<ModelUse | null>(null);
  protected readonly error = signal<string | null>(null);

  ngOnInit(): void {
    this.admin.modelUse().subscribe({
      next: use => this.use.set(use),
      error: e => this.error.set(errorMessage(e))
    });
  }
}
