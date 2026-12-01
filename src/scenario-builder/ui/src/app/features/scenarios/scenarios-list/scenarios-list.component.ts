import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { EventKind, ScenarioTypeSummary, ScenarioSummary } from '../../../core/models/builder.model';
import { byKind } from '../../../core/models/event-kinds';
import { TopBarComponent } from '../../../shared/components/top-bar/top-bar.component';
import { WelcomeComponent } from '../welcome/welcome.component';
import { can, canOwn } from '../../../core/services/access';
import { MeService } from '../../../core/services/me.service';

type SortKey = 'name' | 'scenarioType' | 'stage' | 'owner' | 'role' | 'updated';

/**
 * Every scenario as a grid to search, sort and archive, and a new one from a scenario type. A new scenario opens on its
 * Context page, so the agent has what the designer already knows before the first question.
 */
@Component({
  selector: 'app-scenarios-list',
  standalone: true,
  imports: [DatePipe, RouterLink, TopBarComponent, WelcomeComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './scenarios-list.component.html',
  styleUrls: ['./scenarios-list.component.scss']
})
export class ScenariosListComponent implements OnInit {
  private readonly api = inject(BuilderApiService);
  private readonly router = inject(Router);
  private readonly me = inject(MeService).me;
  /** Content Developers and Administrators create scenarios. */
  protected readonly canCreate = computed(() => can(this.me(), 'CreateScenarios'));

  protected readonly columns: { key: SortKey; label: string }[] = [
    { key: 'name', label: 'Name' },
    { key: 'scenarioType', label: 'Scenario Type' },
    { key: 'stage', label: 'Stage' },
    { key: 'owner', label: 'Owner' },
    { key: 'role', label: 'Your Role' },
    { key: 'updated', label: 'Updated' }
  ];

  protected readonly scenarios = signal<ScenarioSummary[]>([]);
  protected readonly scenarioTypes = signal<ScenarioTypeSummary[]>([]);
  /** The new-scenario picker's options, grouped by kind of event. */
  protected readonly scenarioTypeGroups = computed(() => byKind(this.scenarioTypes()));
  protected readonly name = signal('');

  /** Owners (and Administrators) archive and restore. */
  protected owns(scenario: ScenarioSummary): boolean {
    return canOwn(this.me(), scenario.yourRole);
  }
  protected readonly scenarioTypeId = signal('');
  protected readonly query = signal('');
  protected readonly sort = signal<{ key: SortKey; ascending: boolean }>({ key: 'updated', ascending: false });
  protected readonly showArchived = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly archivedCount = computed(() => this.scenarios().filter(s => s.archived).length);

  protected readonly rows = computed(() => {
    const words = this.query().trim().toLowerCase();
    const { key, ascending } = this.sort();
    return this.scenarios()
      .filter(s => this.showArchived() || !s.archived)
      .filter(s => !words || [s.name, s.slug, s.owner, this.scenarioTypeName(s.scenarioTypeId)].some(v => v.toLowerCase().includes(words)))
      .sort((a, b) => (ascending ? 1 : -1) * compare(this.value(a, key), this.value(b, key)));
  });

  ngOnInit(): void {
    this.api.getScenarios().subscribe({
      next: scenarios => this.scenarios.set(scenarios),
      error: e => this.error.set(errorMessage(e))
    });
    this.api.getScenarioTypes().subscribe(scenarioTypes => {
      this.scenarioTypes.set(scenarioTypes);
      this.scenarioTypeId.set(scenarioTypes[0]?.id ?? '');
    });
  }

  protected create(): void {
    this.api.createScenario(this.name().trim(), this.scenarioTypeId()).subscribe({
      next: scenario => this.router.navigate(['/scenarios', scenario.id, 'context']),
      error: e => this.error.set(errorMessage(e))
    });
  }

  protected archive(scenario: ScenarioSummary, archived: boolean): void {
    this.error.set(null);
    this.api.archive(scenario.id, archived).subscribe({
      next: changed => this.scenarios.update(all => all.map(s => s.id === changed.id ? changed : s)),
      error: e => this.error.set(errorMessage(e))
    });
  }

  /** A column sorts ascending first; the same column again reverses it. */
  protected sortBy(key: SortKey): void {
    this.sort.update(sort => ({ key, ascending: sort.key === key ? !sort.ascending : true }));
  }

  protected ariaSort(key: SortKey): string | null {
    const sort = this.sort();
    return sort.key === key ? (sort.ascending ? 'ascending' : 'descending') : null;
  }

  /** Its scenario type's kind of event, for the colour the welcome gives it; none for a type no longer offered. */
  protected scenarioTypeKind(id: string): EventKind | null {
    const scenarioType = this.scenarioTypes().find(k => k.id === id);
    return scenarioType ? (scenarioType.kind ?? 'exercise') : null;
  }

  protected scenarioTypeName(id: string): string {
    return this.scenarioTypes().find(k => k.id === id)?.name ?? id;
  }

  protected typed(event: Event): void {
    this.name.set((event.target as HTMLInputElement).value);
  }

  protected searched(event: Event): void {
    this.query.set((event.target as HTMLInputElement).value);
  }

  protected picked(event: Event): void {
    this.scenarioTypeId.set((event.target as HTMLSelectElement).value);
  }

  private value(s: ScenarioSummary, key: SortKey): string | number {
    switch (key) {
      case 'scenarioType': return this.scenarioTypeName(s.scenarioTypeId);
      case 'stage': return s.stage;
      case 'owner': return s.owner;
      case 'role': return s.yourRole ?? '';
      case 'updated': return s.updated;
      default: return s.name;
    }
  }
}

function compare(a: string | number, b: string | number): number {
  return typeof a === 'number' && typeof b === 'number' ? a - b : String(a).localeCompare(String(b), undefined, { sensitivity: 'base' });
}
