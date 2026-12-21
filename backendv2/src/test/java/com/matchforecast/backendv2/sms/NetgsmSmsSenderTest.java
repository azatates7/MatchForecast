package com.matchforecast.backendv2.sms;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Netgsm numara biçimi ve cevap kodu (v1'deki NetgsmSmsSender).
 */
class NetgsmSmsSenderTest {

    private final NetgsmSmsSender sender = new NetgsmSmsSender(JsonMapper.builder().build(), false, "https://api.netgsm.com.tr", "u", "p", "H", 15);

    @Test
    void turkishNumbersAreDomesticOthersInternational() {
        assertThat(NetgsmSmsSender.netgsmNumber("+905321234567")).isEqualTo("5321234567");
        assertThat(NetgsmSmsSender.netgsmNumber("+447700900123")).isEqualTo("00447700900123");
    }

    @Test
    void readsResultCode() {
        assertThat(sender.resultCode("{\"code\":\"00\",\"jobid\":\"1\"}")).isEqualTo("00");
        assertThat(sender.resultCode("{\"code\":30}")).isEqualTo("30");
        assertThat(sender.resultCode("not json")).isNull();
    }

    @Test
    void disabledSenderThrows() {
        assertThatThrownBy(() -> sender.send("+905321234567", "x")).isInstanceOf(IllegalStateException.class);
    }
}