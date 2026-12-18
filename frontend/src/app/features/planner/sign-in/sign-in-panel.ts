import {
  Component,
  ElementRef,
  afterRenderEffect,
  effect,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { Auth, AuthErrorKey, authErrorKey } from '../../../core/auth/auth';
import { I18n } from '../../../core/i18n/i18n';

/** `code` is the default: a sign-in code by email. The others are the password login. */
type Mode = 'code' | 'signIn' | 'signUp' | 'reset';
type Action = 'google' | 'form';

/**
 * The signed-out gate: Google, a sign-in code sent by email, or email and password with sign-up
 * and password reset.
 */
@Component({
  selector: 'app-sign-in-panel',
  templateUrl: './sign-in-panel.html',
  styleUrl: './sign-in-panel.scss',
})
export class SignInPanel {
  protected readonly auth = inject(Auth);
  protected readonly i18n = inject(I18n);

  protected readonly mode = signal<Mode>('code');
  protected readonly email = signal('');
  protected readonly password = signal('');
  protected readonly code = signal('');
  /** The button whose sign-in is running; every button is disabled meanwhile. */
  protected readonly busy = signal<Action | null>(null);
  protected readonly error = signal<AuthErrorKey | null>(null);
  protected readonly resetSentTo = signal<string | null>(null);
  /** Set once a code is on its way: the form then asks for the code. */
  protected readonly codeSentTo = signal<string | null>(null);
  protected readonly resent = signal(false);

  private readonly codeInput = viewChild<ElementRef<HTMLInputElement>>('codeInput');

  constructor() {
    // The link in the email was used, wrong or expired: say so here.
    effect(() => {
      const linkError = this.auth.codeLinkError();
      if (!linkError) return;
      this.error.set(authErrorKey(linkError));
      this.auth.codeLinkError.set(null);
    });
    // Without codes (mail not set up yet) the email part is the password login.
    effect(() => {
      if (this.auth.codesEnabled() === false && this.mode() === 'code') this.mode.set('signIn');
    });
    // Put the cursor in the code field as it appears, so iOS offers the code from Mail at once.
    afterRenderEffect(() => this.codeInput()?.nativeElement.focus());
  }

  protected setMode(mode: Mode) {
    this.mode.set(mode);
    this.error.set(null);
    this.resetSentTo.set(null);
    this.codeSentTo.set(null);
    this.code.set('');
    this.resent.set(false);
  }

  protected google() {
    return this.run('google', () => this.auth.signInWithGoogle());
  }

  /** Signs in by itself once six digits are in, as when iOS fills the code in. */
  protected onCode(value: string) {
    this.code.set(value);
    if (value.replace(/\D/g, '').length === 6 && this.busy() === null) void this.verifyCode();
  }

  protected resend() {
    return this.run('form', async () => {
      await this.auth.sendLoginCode(this.codeSentTo()!);
      this.resent.set(true);
    });
  }

  protected submit(event: Event) {
    event.preventDefault();
    const email = this.email();
    switch (this.mode()) {
      case 'code':
        if (this.codeSentTo()) return this.verifyCode();
        return this.run('form', async () => {
          await this.auth.sendLoginCode(email);
          this.codeSentTo.set(email.trim());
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

  protected providerName(id: string) {
    return this.i18n.t().planner.accountPage.providers[id] ?? id;
  }

  private verifyCode() {
    return this.run('form', () => this.auth.signInWithCode(this.codeSentTo()!, this.code()));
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
