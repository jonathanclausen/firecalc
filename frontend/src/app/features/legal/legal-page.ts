import { Component, DestroyRef, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { I18n } from '../../core/i18n/i18n';
import { LEGAL_INFO } from './legal-info';
import { LEGAL_TEXTS, LegalKind } from './legal-texts';

/** The privacy policy or the terms of use, picked by the route's `kind`. Public and server-rendered. */
@Component({
  selector: 'app-legal-page',
  imports: [RouterLink],
  templateUrl: './legal-page.html',
  styleUrl: './legal-page.scss',
})
export class LegalPage {
  protected readonly i18n = inject(I18n);
  protected readonly info = LEGAL_INFO;

  protected readonly kind = toSignal(
    inject(ActivatedRoute).data.pipe(map((d) => d['kind'] as LegalKind)),
    { requireSync: true },
  );
  protected readonly doc = computed(() => LEGAL_TEXTS[this.i18n.lang()][this.kind()](LEGAL_INFO));
  protected readonly other = computed<LegalKind>(() =>
    this.kind() === 'privacy' ? 'terms' : 'privacy',
  );
  protected readonly updated = computed(() =>
    new Date(`${LEGAL_INFO.updated}T12:00:00Z`).toLocaleDateString(this.i18n.locale(), {
      day: 'numeric',
      month: 'long',
      year: 'numeric',
    }),
  );

  constructor() {
    this.i18n.pageTitle.set(
      (t) => `${this.kind() === 'privacy' ? t.legal.privacy : t.legal.terms} · ${t.brand.name}`,
    );
    inject(DestroyRef).onDestroy(() => this.i18n.pageTitle.set((t) => t.pageTitle));
  }

  protected isList(block: unknown): block is { list: string[] } {
    return typeof block === 'object' && block !== null;
  }
}
