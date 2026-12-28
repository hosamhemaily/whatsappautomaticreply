import { CommonModule, DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, HostListener, OnInit, computed, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { metaLoginConfig } from './meta-login.config';

declare global {
  interface Window {
    fbAsyncInit?: () => void;
    FB?: {
      init: (options: { appId: string; cookie: boolean; xfbml: boolean; version: string }) => void;
      login: (callback: (response: { authResponse?: { code?: string }; status?: string }) => void, options: Record<string, unknown>) => void;
    };
  }
}

interface Conversation {
  id: string; waId: string; name?: string | null; messageCount: number;
  lastMessage?: { text: string; direction: string; createdAt: string; status: string; source?: string | null } | null;
}
interface InboxMessage { id: string; direction: 'inbound' | 'outbound'; text: string; status: string; source?: string; createdAt: string; }
interface BusinessProfile {
  businessName: string; businessType: string; services: string; pricing: string; policies: string;
  trialLink: string; replyLanguage: string; tone: string; additionalInstructions: string;
  customerGoals: string; informationToCollect: string; availability: string; afterRequest: string; updatedAt?: string;
}
interface MetaSignupResult { businessId: string; wabaId: string; phoneNumberId: string; }

const emptyBusinessProfile = (): BusinessProfile => ({
  businessName: '', businessType: '', services: '', pricing: '', policies: '', trialLink: '',
  replyLanguage: 'customer', tone: 'friendly', additionalInstructions: '', customerGoals: '',
  informationToCollect: '', availability: '', afterRequest: '',
});

@Component({
  imports: [CommonModule, FormsModule, DatePipe], selector: 'app-root',
  styleUrl: './app.css', templateUrl: './app.html',
})
export class App implements OnInit {
  readonly authenticated = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly password = signal('');
  readonly conversations = signal<Conversation[]>([]);
  readonly messages = signal<InboxMessage[]>([]);
  readonly selected = signal<Conversation | null>(null);
  readonly search = signal('');
  readonly filterMode = signal<'all' | 'needs-reply'>('all');
  readonly draft = signal('');
  readonly sending = signal(false);
  readonly view = signal<'inbox' | 'business'>('inbox');
  businessProfile: BusinessProfile = emptyBusinessProfile();
  readonly profileLoading = signal(false);
  readonly profileSaving = signal(false);
  readonly profileSaved = signal(false);
  readonly metaSignupBusy = signal(false);
  readonly metaSignupStatus = signal('');
  readonly metaSignupDetails = signal('');
  private pendingSignupCode: string | null = null;
  private pendingSignupResult: MetaSignupResult | null = null;
  private completingSignup = false;
  readonly filtered = computed(() => {
    const q = this.search().trim().toLowerCase();
    return this.conversations().filter(c => (this.filterMode() !== 'needs-reply' || c.lastMessage?.direction === 'inbound') && (!q || `${c.name ?? ''} ${c.waId} ${c.lastMessage?.text ?? ''}`.toLowerCase().includes(q)));
  });

  constructor(private http: HttpClient) {}

  ngOnInit(): void {
    this.loadFacebookSdk();
    this.http.get<{ authenticated: boolean }>('/api/auth/session', { withCredentials: true }).subscribe({
      next: () => { this.authenticated.set(true); this.refresh(); this.startPolling(); },
      error: () => this.authenticated.set(false),
    });
  }

  private loadFacebookSdk(): void {
    window.fbAsyncInit = () => {
      window.FB?.init({ appId: metaLoginConfig.appId, cookie: true, xfbml: true, version: metaLoginConfig.graphVersion });
    };
    if (document.getElementById('facebook-jssdk')) return;
    const script = document.createElement('script');
    script.id = 'facebook-jssdk';
    script.async = true;
    script.defer = true;
    script.crossOrigin = 'anonymous';
    script.src = 'https://connect.facebook.net/en_US/sdk.js';
    document.head.appendChild(script);
  }

  connectWhatsApp(): void {
    this.metaSignupStatus.set('');
    this.metaSignupDetails.set('');
    this.pendingSignupCode = null;
    this.pendingSignupResult = null;
    this.completingSignup = false;
    if (!window.FB) {
      this.metaSignupStatus.set('Meta login is still loading. Wait a moment, then try again.');
      return;
    }
    this.metaSignupBusy.set(true);
    window.FB.login(response => {
      this.metaSignupBusy.set(false);
      if (response.authResponse?.code) {
        this.pendingSignupCode = response.authResponse.code;
        this.metaSignupStatus.set('Meta authorization received. Finishing the secure connection…');
        this.completeMetaSignupIfReady();
      } else {
        this.pendingSignupCode = null;
        this.pendingSignupResult = null;
        this.metaSignupStatus.set('The Meta signup flow was closed or did not return an authorization code. Check the login configuration and try again.');
      }
    }, {
      config_id: metaLoginConfig.configurationId,
      response_type: 'code',
      override_default_response_type: true,
      extras: { version: 'v5' },
    });
  }

  @HostListener('window:message', ['$event'])
  onMetaSignupMessage(event: MessageEvent): void {
    if (event.origin !== 'https://www.facebook.com' && event.origin !== 'https://web.facebook.com') return;
    let data: any = event.data;
    if (typeof data === 'string') {
      try { data = JSON.parse(data); } catch { return; }
    }
    if (data?.type !== 'WA_EMBEDDED_SIGNUP') return;
    if (data.event === 'FINISH' || data.event === 'FINISH_WHATSAPP_BUSINESS_APP_ONBOARDING') {
      const details = data.data ?? {};
      const wabaId = Array.isArray(details.messaging_account_ids) ? details.messaging_account_ids[0] : details.waba_id;
      if (!details.business_id || !wabaId || !details.phone_number_id) {
        this.metaSignupStatus.set('Meta finished signup but did not provide all account IDs needed to save the connection.');
        this.metaSignupBusy.set(false);
        return;
      }
      this.pendingSignupResult = { businessId: details.business_id, wabaId, phoneNumberId: details.phone_number_id };
      this.metaSignupStatus.set('Meta signup finished. Saving the authorization securely…');
      this.completeMetaSignupIfReady();
    } else if (data.event === 'CANCEL') {
      this.metaSignupStatus.set('Signup was cancelled. No connection was saved.');
      this.metaSignupBusy.set(false);
    } else if (data.event === 'ERROR') {
      this.metaSignupStatus.set(`Meta signup error: ${data.data?.error_message ?? 'Check the Meta login configuration.'}`);
      this.metaSignupBusy.set(false);
    }
  }

  private completeMetaSignupIfReady(): void {
    if (!this.pendingSignupCode || !this.pendingSignupResult || this.completingSignup) return;
    this.completingSignup = true;
    this.metaSignupBusy.set(true);
    this.http.post<{ connected: boolean; businessId: string; wabaId: string; phoneNumberId: string; displayPhoneNumber?: string }>(
      '/api/meta/embedded-signup/complete',
      { code: this.pendingSignupCode, ...this.pendingSignupResult },
      { withCredentials: true },
    ).subscribe({
      next: result => {
        this.metaSignupStatus.set('WhatsApp authorization was exchanged and saved securely. No phone registration was requested.');
        this.metaSignupDetails.set(`Business account ID: ${result.wabaId} · Phone number ID: ${result.phoneNumberId}${result.displayPhoneNumber ? ` · Number: ${result.displayPhoneNumber}` : ''}`);
        this.metaSignupBusy.set(false);
        this.pendingSignupCode = null;
        this.pendingSignupResult = null;
      },
      error: response => {
        this.metaSignupStatus.set(response.error?.detail ?? response.error?.error ?? 'Could not securely finish the Meta connection. Restart signup and check the API settings.');
        this.metaSignupBusy.set(false);
        this.pendingSignupCode = null;
        this.pendingSignupResult = null;
      },
    });
  }

  login(): void {
    this.busy.set(true); this.error.set('');
    this.http.post('/api/auth/login', { password: this.password() }, { withCredentials: true }).subscribe({
      next: () => { this.authenticated.set(true); this.password.set(''); this.busy.set(false); this.refresh(); this.startPolling(); },
      error: () => { this.error.set('Could not sign in. Check your dashboard password and API connection.'); this.busy.set(false); },
    });
  }

  logout(): void {
    this.http.post('/api/auth/logout', {}, { withCredentials: true }).subscribe({ next: () => { this.authenticated.set(false); this.selected.set(null); } });
  }

  showBusinessSettings(): void {
    this.view.set('business');
    this.profileSaved.set(false);
    this.loadBusinessProfile();
  }

  private loadBusinessProfile(): void {
    this.profileLoading.set(true);
    this.http.get<BusinessProfile>('/api/business-profile', { withCredentials: true }).subscribe({
      next: profile => { this.businessProfile = { ...emptyBusinessProfile(), ...profile }; this.profileLoading.set(false); },
      error: response => { this.error.set(response.error?.detail ?? response.error?.title ?? 'Could not load business profile.'); this.profileLoading.set(false); },
    });
  }

  saveBusinessProfile(): void {
    if (this.profileSaving()) return;
    this.profileSaving.set(true); this.profileSaved.set(false); this.error.set('');
    this.http.put<BusinessProfile>('/api/business-profile', this.businessProfile, { withCredentials: true }).subscribe({
      next: profile => { this.businessProfile = profile; this.profileSaved.set(true); this.profileSaving.set(false); },
      error: response => { this.error.set(response.error?.error ?? response.error?.detail ?? 'Could not save business profile.'); this.profileSaving.set(false); },
    });
  }

  refresh(): void {
    this.http.get<Conversation[]>('/api/conversations', { withCredentials: true }).subscribe({
      next: rows => { this.conversations.set(rows); if (this.selected()) this.select(rows.find(x => x.id === this.selected()?.id) ?? null); },
      error: () => this.error.set('Unable to load conversations. Check that the API and database are running.'),
    });
  }

  private pollingStarted = false;
  private startPolling(): void {
    if (this.pollingStarted) return;
    this.pollingStarted = true;
    window.setInterval(() => { if (this.authenticated()) this.refresh(); }, 15000);
  }

  select(conversation: Conversation | null): void {
    this.selected.set(conversation);
    this.messages.set([]);
    if (!conversation) return;
    this.http.get<InboxMessage[]>(`/api/conversations/${conversation.id}/messages`, { withCredentials: true }).subscribe({
      next: rows => this.messages.set(rows), error: () => this.error.set('Could not load this conversation.'),
    });
  }

  send(): void {
    const conversation = this.selected(); const text = this.draft().trim();
    if (!conversation || !text || this.sending()) return;
    this.sending.set(true); this.error.set('');
    this.http.post(`/api/conversations/${conversation.id}/reply`, { text }, { withCredentials: true }).subscribe({
      next: () => { this.draft.set(''); this.sending.set(false); this.select(conversation); this.refresh(); },
      error: response => { this.error.set(response.error?.detail ?? response.error?.title ?? 'Reply could not be sent. Check Meta test credentials and the 24-hour service window.'); this.sending.set(false); },
    });
  }

  displayName(c: Conversation): string { return c.name?.trim() || `+${c.waId}`; }
  initials(c: Conversation): string { return (c.name?.trim() || c.waId).slice(0, 1).toUpperCase(); }
}
