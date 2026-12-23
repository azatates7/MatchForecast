import { TestBed } from '@angular/core/testing';
import { AskPanel } from './ask-panel';

describe('AskPanel', () => {
  // Test ortamı (jsdom) kaydırmayı desteklemez.
  beforeAll(() => { Element.prototype.scrollTo = () => {}; });

  it('clears the chat when another match is opened, and keeps it when the same match is reopened', () => {
    const fixture = TestBed.createComponent(AskPanel);
    const show = (matchId: number | null) => {
      fixture.componentRef.setInput('matchId', matchId);
      fixture.detectChanges();
    };
    const messages = () => fixture.nativeElement.querySelectorAll('.ask-msg').length;
    fixture.componentRef.setInput('open', true);
    show(1);
    fixture.componentInstance['messages'].set([{ from: 'user', text: 'Bu maç ne olur ?' }]);
    fixture.componentInstance['busy'].set(true);
    fixture.detectChanges();
    expect(messages()).toBe(1);
    expect(fixture.nativeElement.textContent).toContain('Analiz ediyorum...');

    show(null);
    show(1);
    expect(messages()).toBe(1);

    show(2);
    fixture.detectChanges();
    expect(messages()).toBe(0);
    expect(fixture.componentInstance['busy']()).toBe(false);
  });
});
