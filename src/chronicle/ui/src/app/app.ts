import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { FooterComponent } from './shared/footer.component';
import { GuideComponent } from './shared/help/guide.component';
import { TopBarComponent } from './shared/top-bar.component';

/** The bar over every page, the routed page, the footer under it, and the Guide that slides in beside them. */
@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, TopBarComponent, FooterComponent, GuideComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<app-top-bar /><router-outlet /><app-footer /><app-guide />`,
  styles: [`
    :host { display: flex; flex-direction: column; height: 100vh; }
    :host > :not(app-top-bar):not(router-outlet):not(app-footer):not(app-guide) { flex: 1 1 0; min-height: 0; }
  `]
})
export class App {}
