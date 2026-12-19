import { ChangeDetectionStrategy, Component, computed, effect, input, output, signal, untracked } from '@angular/core';
import { NamedPerson, PeopleAnswer, PersonGroup } from '../../../../core/models/builder.model';

/** A stored people answer, or nothing, as one with both lists. */
export function peopleOf(value: unknown): PeopleAnswer {
  const v = value && typeof value === 'object' && !Array.isArray(value) ? (value as Partial<PeopleAnswer>) : {};
  return { groups: [...(v.groups ?? [])], named: [...(v.named ?? [])], ...(v.unstructured ? { unstructured: v.unstructured } : {}) };
}

/**
 * Whether a row says something and has no name: a group with more than one person, a role, an employer, a description or a named member, or
 * a person with a role, an employer, a description or a group. Such a row is not saved, so Save waits for its name.
 */
export function unnamedRows(p: PeopleAnswer): boolean {
  const blank = (s?: string) => !s?.trim();
  return p.groups.some(g => blank(g.name) && (g.count > 1 || !!g.role || !!g.organization || !!g.description || p.named.some(n => !!n.group && n.group === g.id)))
    || p.named.some(n => blank(n.name) && (!!n.role || !!n.organization || !!n.description || !!n.group));
}

/** How many simulated users the answer makes: each group's count (at least its named members) and the named people in no group. */
export function peopleTotal(p: PeopleAnswer): number {
  const members = (g: PersonGroup) => p.named.filter(n => n.group === g.id || n.group === g.name).length;
  const grouped = new Set(p.groups.flatMap(g => [g.id, g.name]));
  return p.groups.reduce((sum, g) => sum + Math.max(g.count, members(g)), 0) + p.named.filter(n => !n.group || !grouped.has(n.group)).length;
}

/**
 * A scenario's simulated users: its groups, each with how many people, and the people the story needs by name. Read,
 * it is two tables and a total. Edited, each row is a line of fields, and every change is sent up as the whole answer.
 * An older scenario's sentence about its groups is shown until groups are made of it: nobody is made from a sentence.
 */
@Component({
  selector: 'app-people-answer',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './people-answer.component.html',
  styleUrls: ['./people-answer.component.scss']
})
export class PeopleAnswerComponent {
  readonly value = input<unknown>();
  readonly editing = input(false);
  /** The scenario's organizations, to pick an employer from. */
  readonly organizations = input<string[]>([]);
  /** The answer as edited, on every change. */
  readonly changed = output<PeopleAnswer>();

  protected readonly people = signal<PeopleAnswer>({ groups: [], named: [] });
  protected readonly total = computed(() => peopleTotal(this.people()));
  protected readonly unnamed = computed(() => unnamedRows(this.people()));
  protected readonly inGroups = computed(() => this.total() - this.alone());
  protected readonly alone = computed(() => {
    const p = this.people();
    return p.named.filter(n => !this.groupOf(n)).length;
  });

  constructor() {
    // What is stored, until it is edited; editing starts from it.
    // An answer stored anew while it is being edited (the assistant added a group) doesn't replace the edit on screen:
    // what is shown is what Save sends.
    effect(() => {
      const stored = peopleOf(this.value());
      const editing = this.editing();
      untracked(() => {
        if (!editing || !this.wasEditing) {
          this.people.set(stored);
        }
        this.wasEditing = editing;
      });
    });
  }

  private wasEditing = false;

  protected groupOf(person: NamedPerson): PersonGroup | undefined {
    if (!person.group) {
      return undefined;
    }
    return this.people().groups.find(g => g.id !== undefined && g.id === person.group) ?? this.people().groups.find(g => g.name === person.group);
  }

  protected namedIn(group: PersonGroup): NamedPerson[] {
    return this.people().named.filter(n => this.groupOf(n) === group);
  }

  protected membersText(members: NamedPerson[]): string {
    return members.map(m => m.name).join(', ');
  }

  /** A group's own key for a named person to point at: its id once stored, its name before. */
  protected keyOf(group: PersonGroup): string {
    return group.id ?? group.name;
  }

  protected addGroup(): void {
    // Its id is made here, so its members point at it whatever it is called, and doesn't say its name: participants
    // read a named person's group id.
    const id = 'pool-' + Array.from(crypto.getRandomValues(new Uint8Array(5)), b => b.toString(16).padStart(2, '0')).join('');
    this.update(p => ({ ...p, groups: [...p.groups, { id, name: '', count: 1 }] }));
  }

  protected addPerson(): void {
    this.update(p => ({ ...p, named: [...p.named, { name: '' }] }));
  }

  protected removeGroup(index: number): void {
    this.update(p => {
      const gone = p.groups[index];
      return {
        ...p,
        groups: p.groups.filter((_, i) => i !== index),
        named: p.named.map(n => (n.group === gone.id || n.group === gone.name ? { ...n, group: undefined } : n))
      };
    });
  }

  protected removePerson(index: number): void {
    this.update(p => ({ ...p, named: p.named.filter((_, i) => i !== index) }));
  }

  protected clearSentence(): void {
    this.update(({ unstructured: _, ...rest }) => rest);
  }

  protected setGroup(index: number, field: keyof PersonGroup, event: Event): void {
    const raw = (event.target as HTMLInputElement | HTMLSelectElement).value;
    this.update(p => {
      const before = p.groups[index];
      const group = { ...before, [field]: field === 'count' ? Math.max(1, Math.floor(Number(raw)) || 1) : field === 'name' ? raw : raw || undefined } as PersonGroup;
      // A group not stored yet is pointed at by its name, which follows it when it is renamed.
      const named = field === 'name' && !before.id && before.name ? p.named.map(n => (n.group === before.name ? { ...n, group: group.name || undefined } : n)) : p.named;
      return { ...p, groups: p.groups.map((g, i) => (i === index ? group : g)), named };
    });
  }

  protected setPerson(index: number, field: keyof NamedPerson, event: Event): void {
    const raw = (event.target as HTMLInputElement | HTMLSelectElement).value;
    this.update(p => ({ ...p, named: p.named.map((n, i) => (i === index ? { ...n, [field]: field === 'name' ? raw : raw || undefined } : n)) }));
  }

  private update(change: (p: PeopleAnswer) => PeopleAnswer): void {
    this.people.update(change);
    this.changed.emit(this.people());
  }
}
