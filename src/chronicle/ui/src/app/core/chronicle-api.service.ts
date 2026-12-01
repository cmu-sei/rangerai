import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import { Audience, ChronicleRecord, ChronicleSummary, Entry, LocalUser, Member, StreamEvent } from './chronicle.model';
import { apiUrl } from './address';

@Injectable({ providedIn: 'root' })
export class ChronicleApiService {
  private readonly http = inject(HttpClient);

  getChronicles(): Observable<ChronicleSummary[]> {
    return this.http.get<ChronicleSummary[]>(apiUrl('chronicles'));
  }

  /** Archives an event, hiding it from the list, or brings it back. */
  archive(id: string, archived: boolean): Observable<ChronicleSummary> {
    return this.http.put<ChronicleSummary>(apiUrl(`chronicles/${encodeURIComponent(id)}/archive`), { archived });
  }

  /** One event, as an audience may see it. */
  getChronicle(id: string, audience: Audience): Observable<ChronicleRecord> {
    return this.http.get<ChronicleRecord>(apiUrl(`chronicles/${encodeURIComponent(id)}`), { params: { audience } });
  }

  /** The caller's rung on an event: the highest audience they may read it as. Null if the API didn't say. */
  rungOf(id: string): Observable<Audience | null> {
    return this.http
      .get(apiUrl(`chronicles/${encodeURIComponent(id)}`), { params: { audience: 'participant' }, observe: 'response' })
      .pipe(map(response => (response.headers.get('X-Chronicle-Rung') as Audience | null) ?? null));
  }

  /** An event's members and their rungs. For Designers. */
  members(id: string): Observable<Member[]> {
    return this.http.get<Member[]>(apiUrl(`chronicles/${encodeURIComponent(id)}/members`));
  }

  /** Adds a member, or moves one to another rung. */
  setMember(id: string, username: string, rung: Audience): Observable<Member> {
    return this.http.put<Member>(apiUrl(`chronicles/${encodeURIComponent(id)}/members/${encodeURIComponent(username)}`), { rung });
  }

  removeMember(id: string, username: string): Observable<void> {
    return this.http.delete<void>(apiUrl(`chronicles/${encodeURIComponent(id)}/members/${encodeURIComponent(username)}`));
  }

  /** Local mode's users, for Administrators. */
  users(): Observable<LocalUser[]> {
    return this.http.get<LocalUser[]>(apiUrl('users'));
  }

  addUser(user: { username: string; password: string; displayName?: string; roles: string[] }): Observable<LocalUser> {
    return this.http.post<LocalUser>(apiUrl('users'), user);
  }

  updateUser(username: string, change: { displayName?: string; roles?: string[]; disabled?: boolean }): Observable<LocalUser> {
    return this.http.put<LocalUser>(apiUrl(`users/${encodeURIComponent(username)}`), change);
  }

  resetPassword(username: string, password: string): Observable<void> {
    return this.http.post<void>(apiUrl(`users/${encodeURIComponent(username)}/password`), { password });
  }

  /**
   * Subscribes to an event's entries as an audience: server-sent `entry` events, the visible history first and then
   * each new entry as it is stored. The browser reconnects on its own after an error, resuming from the last id.
   */
  stream(id: string, audience: Audience): Observable<StreamEvent> {
    return new Observable<StreamEvent>(subscriber => {
      if (typeof EventSource === 'undefined') return;
      const source = new EventSource(apiUrl(`chronicles/${encodeURIComponent(id)}/entries/stream?audience=${audience}`));
      source.onopen = () => subscriber.next({ type: 'open' });
      source.onerror = () => subscriber.next({ type: 'error' });
      source.addEventListener('entry', event => {
        try {
          subscriber.next({ type: 'entry', entry: JSON.parse((event as MessageEvent<string>).data) as Entry });
        } catch {
          // A malformed event is skipped; the next refresh reads the record whole.
        }
      });
      return () => source.close();
    });
  }
}

/** Words for a failed call. */
export function errorMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const detail = (error.error as { detail?: string } | null)?.detail;
    if (detail && error.status !== 404) return detail;
    if (error.status === 0) return 'The Chronicle API is not reachable.';
    if (error.status === 404) return 'There is no such event.';
    return `The API answered HTTP ${error.status}.`;
  }
  return String(error);
}
