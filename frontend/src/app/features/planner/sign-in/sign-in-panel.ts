import { Component, effect, inject, signal } from '@angular/core';
import { Auth, AuthErrorKey, authErrorKey } from '../../../core/auth/auth';
import { I18n } from '../../../core/i18n/i18n';

/** `link` is the default: email a sign-in link. The others are the password login. */
type Mode = 'link' | 'signIn' | 'signUp' | 'reset';
type Action = 'google' | 'facebook' | 'form';

/**
 * The signed-out gate: Google, Facebook, an emailed sign-in link, or email and password with
 * sign-up and password reset.
 */
@Component({
  selector: 'app-sign-in-panel',
  templateUrl: './sign-in-panel.html',
  styleUrl: './sign-in-panel.scss',
})
export class SignInPanel {
  protected readonly auth = inject(Auth);
  protected readonly i18n = inject(I18n);

  protected readonly mode = signal<Mode>('link');
  protected readonly email = signal('');
  protected readonly password = signal('');
  /** The button whose sign-in is running; every button is disabled meanwhile. */
  protected readonly busy = signal<Action | null>(null);
  protected readonly error = signal<AuthErrorKey | null>(null);
  protected readonly resetSentTo = signal<string | null>(null);
  protected readonly linkSentTo = signal<string | null>(null);

  constructor() {
    // A sign-in link that was used or had expired: say so here and offer a new one.
    effect(() => {
      const linkError = this.auth.linkError();
      if (!linkError) return;
      this.error.set(authErrorKey(linkError));
      this.auth.linkError.set(null);
    });
  }

  protected setMode(mode: Mode) {
    this.mode.set(mode);
    this.error.set(null);
    this.resetSentTo.set(null);
    this.linkSentTo.set(null);
  }

  protected google() {
    return this.run('google', () => this.auth.signInWithGoogle());
  }

  protected facebook() {
    return this.run('facebook', () => this.auth.signInWithFacebook());
  }

  protected submit(event: Event) {
    event.preventDefault();
    const email = this.email();
    if (this.auth.linkNeedsEmail()) {
      return this.run('form', () => this.auth.completeSignInLink(email));
    }
    switch (this.mode()) {
      case 'link':
        return this.run('form', async () => {
          await this.auth.sendSignInLink(email);
          this.linkSentTo.set(email.trim());
        });
      case 'signIn':
        return this.run('form', () => this.auth.signInWithPassword(email, this.password()));
      case 'signUp':
        return this.run('form', () => this.auth.signUp(email, this.password()));
      case 'reset':
        return this.run('form', async () => {
          await this.auth.resetPassword(email);
          this.resetSentTo.set(email.trim());
        });
    }
  }

  protected cancelConfirm() {
    this.auth.cancelSignInLink();
    this.setMode('link');
  }

  protected providerName(id: string) {
    return this.i18n.t().planner.accountPage.providers[id] ?? id;
  }

  private async run(name: Action, action: () => Promise<void>) {
    this.busy.set(name);
    this.error.set(null);
    try {
      await action();
    } catch (error) {
      this.error.set(authErrorKey(error));
    } finally {
      this.busy.set(null);
    }
  }
}
