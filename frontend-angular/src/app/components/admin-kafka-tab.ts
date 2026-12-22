import { Component, computed, inject, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { dismissKafkaDlq, getKafkaDlq, purgeKafkaDlq, replayAllKafkaDlq, replayKafkaDlq, sendDlqTest } from '../core/api';
import type { KafkaDlqMessage, KafkaDlqReplayResult, KafkaDlqReport } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';

/*
 * DLQ sekmesi (kafka.manage; Admin örtük olarak sahip). Açık mesaj kuyruğunun (Kafka ya da RabbitMQ; rapordaki broker) veritabanına kaydedilemeyen tahmin mesajlarını hata nedeniyle listeler; tek tek veya topluca yeniden işler (mesaj ana kuyruğa geri gönderilir, tüketici tekrar kaydeder).
 * Sil: Kafka'da kayıt listeden kaldırılır (Kafka tek mesaj silmez), RabbitMQ'da kalıcı silinir; Tümünü sil: DLQ kalıcı olarak boşaltılır.
 * Test hatası gönder: bozuk bir test mesajı ana kuyruğa yazılır; tüketici onu birkaç saniye içinde DLQ'ya taşır (liste TEST_RELOAD_MS sonra yenilenir).
 * Okuma DLQ'yu değiştirmez. Asıl yetki kontrolü API'dedir (GET/POST /api/admin/kafka/dlq).
 * React karşılığı: frontend/src/components/admin/KafkaTab.tsx
 */
// Test mesajının tüketiciden DLQ'ya geçmesi için beklenen süre; sonra liste yenilenir.
const TEST_RELOAD_MS = 4000;

@Component({
  selector: 'app-kafka-tab',
  templateUrl: './admin-kafka-tab.html',
})
export class KafkaTab implements OnInit {
  protected readonly i18n = inject(I18nService);

  protected readonly report = signal<KafkaDlqReport | null>(null);
  protected readonly state = signal<{ loading: boolean; error?: string }>({ loading: true });
  protected readonly action = signal<ActionState>(idle());
  protected readonly broker = computed(() => this.report()?.broker ?? 'Kafka');

  ngOnInit() {
    this.reload();
  }

  protected async reload() {
    this.state.set({ loading: true });
    try {
      this.report.set(await getKafkaDlq());
      this.state.set({ loading: false });
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    }
  }

  protected num(n: number): string {
    return n.toLocaleString(this.i18n.locale());
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  // Sonuç metni gösterilir; ardından liste yenilenir ki "yeniden işlendi" durumu ve yeni DLQ kayıtları (tekrar başarısız olanlar) görünsün.
  private runReplay(call: () => Promise<KafkaDlqReplayResult>) {
    let info: string | undefined;
    runAction(this.action, async () => {
      const r = await call();
      info = this.i18n.t('kafka.result', { replayed: this.num(r.replayed), skipped: this.num(r.skipped), failed: this.num(r.failed) });
      await this.reload();
    }).then(() => {
      if (info && !this.action().error)
        this.action.set({ busy: false, info });
    });
  }

  protected replay(m: KafkaDlqMessage) {
    this.runReplay(() => replayKafkaDlq(m.partition, m.offset));
  }

  protected replayAll() {
    const report = this.report();
    if (!report || !window.confirm(this.i18n.t('kafka.confirmAll', { n: this.num(report.pending) })))
      return;

    this.runReplay(replayAllKafkaDlq);
  }

  private runAndReload(call: () => Promise<string>) {
    let info: string | undefined;
    runAction(this.action, async () => {
      info = await call();
      await this.reload();
    }).then(() => {
      if (info && !this.action().error)
        this.action.set({ busy: false, info });
    });
  }

  protected dismiss(m: KafkaDlqMessage) {
    if (!window.confirm(this.i18n.t(this.broker() === 'RabbitMQ' ? 'kafka.confirmDismissRabbit' : 'kafka.confirmDismiss')))
      return;

    this.runAndReload(async () => {
      await dismissKafkaDlq(m.partition, m.offset);

      return this.i18n.t('kafka.dismissed');
    });
  }

  protected purge() {
    const report = this.report();
    if (!report || !window.confirm(this.i18n.t('kafka.confirmPurge', { n: this.num(report.total), broker: this.broker() })))
      return;

    this.runAndReload(async () => this.i18n.t('kafka.purged', { n: this.num((await purgeKafkaDlq()).deleted) }));
  }

  protected sendTest() {
    if (!window.confirm(this.i18n.t('kafka.confirmTest', { broker: this.broker() })))
      return;

    this.runAndReload(async () => {
      const r = await sendDlqTest();
      await new Promise(resolve => setTimeout(resolve, TEST_RELOAD_MS));

      return this.i18n.t('kafka.testSent', { destination: r.destination });
    });
  }
}