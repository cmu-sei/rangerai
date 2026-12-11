import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { apiUrl, appUrl } from './address';

/** GET /api/version, as Mission Control's API answers it too. */
export interface ApiVersion {
  version: string;
  /** The commit the API's image was built from; absent on a development build. */
  commit?: string | null;
}

/**
 * What is running, read once: the API's release number and the commit its image was built from (GET /api/version),
 * and the commit this UI's image was built from (build.json, which the image writes beside index.html). The number
 * stays the same from one image to the next; the commits don't. Each is null until it's known, or if it can't be:
 * a development build has no commit.
 */
@Injectable({ providedIn: 'root' })
export class VersionService {
  readonly version = signal<string | null>(null);
  readonly apiCommit = signal<string | null>(null);
  readonly uiCommit = signal<string | null>(null);

  /** "v0.1.0 · api ae35905 · ui 1a2b3c4", with whatever parts are known; null when none is. */
  readonly label = computed(() => {
    const parts = [
      this.version() ? `v${this.version()}` : null,
      this.apiCommit() ? `api ${this.apiCommit()}` : null,
      this.uiCommit() ? `ui ${this.uiCommit()}` : null
    ].filter(Boolean);
    return parts.length ? parts.join(' · ') : null;
  });

  constructor() {
    const http = inject(HttpClient);
    http.get<ApiVersion>(apiUrl('version')).subscribe({
      next: v => {
        this.version.set(v.version);
        this.apiCommit.set(v.commit || null);
      },
      error: () => this.version.set(null)
    });
    // Without an image (ng serve) there is no build.json, and the answer is the page itself: not JSON, so an error.
    http.get<{ commit?: string }>(appUrl('build.json')).subscribe({
      next: b => this.uiCommit.set(typeof b?.commit === 'string' && b.commit ? b.commit : null),
      error: () => this.uiCommit.set(null)
    });
  }
}
