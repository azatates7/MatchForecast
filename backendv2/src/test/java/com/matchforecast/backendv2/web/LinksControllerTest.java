package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.links.ManualLinks;
import com.matchforecast.backendv2.links.TransfermarktImport;
import com.matchforecast.backendv2.links.TransfermarktLinkStore;
import com.matchforecast.backendv2.links.TransfermarktLinkStore.Link;
import com.matchforecast.backendv2.matches.CoachPages;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;

/**
 * Transfermarkt yönlendirmesinin sırası: elle girilen, numara eşleşmesi, ada göre, arama (v1'deki LinksController).
 */
class LinksControllerTest {

    private final TransfermarktLinkStore store = mock(TransfermarktLinkStore.class);
    private final ManualLinks manual = new ManualLinks(
        List.of(new ManualLinks.Team(List.of("Amed", "Amedspor", "Amed SK"), null, 12382, "Amed SK")));
    private final CoachPages coaches = mock(CoachPages.class);
    private final LinksController controller = new LinksController(store, manual, mock(TransfermarktImport.class), coaches);

    @Test
    void manualTeamComesBeforeTheDatabase() {
        assertThat(controller.target("team", 9999, "Amedspor", null)).contains("https://www.transfermarkt.com.tr/amed-sk/startseite/verein/12382");
        verify(store, never()).find(anyString(), anyInt());
    }

    @Test
    void databaseMatchUsesTransfermarktNameThenNameSearchThenQuickSearch() {
        when(store.find("team", 645)).thenReturn(Optional.of(new Link(141, "Galatasaray")));
        when(store.find("team", 1)).thenReturn(Optional.empty());
        when(store.findTeamByName("Ipswich")).thenReturn(Optional.of(new Link(677, "Ipswich Town")));
        when(store.find("player", 7)).thenReturn(Optional.of(new Link(68863, "")));

        assertThat(controller.target("team", 645, "Galatasaray SK", "en")).contains("https://www.transfermarkt.com/galatasaray/startseite/verein/141");
        assertThat(controller.target("team", 1, "Ipswich", null)).contains("https://www.transfermarkt.com.tr/ipswich-town/startseite/verein/677");
        assertThat(controller.target("player", 7, "Mauro Icardi", null)).contains("https://www.transfermarkt.com.tr/mauro-icardi/profil/spieler/68863");
        assertThat(controller.target("player", 8, "Leif Davis", "en"))
            .contains("https://www.transfermarkt.com/schnellsuche/ergebnis/schnellsuche?query=Leif%20Davis");
    }

    @Test
    void coachUsesLeaguePageIdOtherwiseSearchAndUnknownKindIsNotFound() {
        when(coaches.transfermarktId("Ümit Özat")).thenReturn(12345);
        when(coaches.transfermarktId("Okan Buruk")).thenReturn(null);

        assertThat(controller.target("coach", 0, "Ümit Özat", null)).contains("https://www.transfermarkt.com.tr/umit-ozat/profil/trainer/12345");
        assertThat(controller.target("coach", 0, "Okan Buruk", null))
            .contains("https://www.transfermarkt.com.tr/schnellsuche/ergebnis/schnellsuche?query=Okan%20Buruk");
        assertThat(controller.target("referee", 1, "x", null)).isEmpty();
        assertThat(controller.transfermarkt("referee", 1, "x", null).getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
        assertThat(controller.transfermarkt("coach", 0, "Okan Buruk", null).getStatusCode()).isEqualTo(HttpStatus.FOUND);
    }
}