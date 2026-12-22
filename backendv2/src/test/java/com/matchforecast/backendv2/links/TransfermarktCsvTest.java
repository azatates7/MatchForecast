package com.matchforecast.backendv2.links;

import static org.assertj.core.api.Assertions.assertThat;

import java.io.IOException;
import java.io.StringReader;
import java.util.List;

import com.matchforecast.backendv2.links.TransfermarktCsv.Row;
import org.junit.jupiter.api.Test;

/**
 * Reep CSV'sinin okunması (v1'deki TransfermarktLinksTests örnekleri).
 */
class TransfermarktCsvTest {

    private static List<Row> parse(String csv, String kind) throws IOException {
        return TransfermarktCsv.parse(new StringReader(csv), kind);
    }

    @Test
    void readsQuotedPlayersAndSkipsOthers() throws IOException {
        String csv = "\uFEFFname,type,key_api_football,key_transfermarkt\r\n"
            + "\"Icardi, Mauro\",player,1100,68863\r\n"
            + "\"Quote \"\"Q\"\" Name\",Player,1101,555\r\n"
            + "Again,player,1100,999\r\n"
            + "Okan Buruk,coach,5,6\r\n"
            + "No Id,player,,677\r\n";

        assertThat(parse(csv, "player")).containsExactly(
            new Row("player", 1100, 68863, "Icardi, Mauro", ""), new Row("player", 1101, 555, "Quote \"Q\" Name", ""));
    }

    @Test
    void teamsGetAliasKeysAndMayMissTheApiId() throws IOException {
        String csv = "name,key_transfermarkt,key_kicker,key_worldfootball,key_capology,key_clubelo,key_api_football\n"
            + "FC Bayern Munich,27,fc-bayern-muenchen,bayern-muenchen,bayern-munich,Bayern,157\n"
            + "Konyaspor,2293,,,,,";

        assertThat(parse(csv, "team")).containsExactly(
            new Row("team", 157, 27, "FC Bayern Munich", "bayern munich"),
            new Row("team", 0, 27, "FC Bayern Munich", "bayern muenchen"),
            new Row("team", 0, 27, "FC Bayern Munich", "bayern"),
            new Row("team", 0, 2293, "Konyaspor", "konyaspor"));
    }

    @Test
    void missingColumnsYieldNothing() throws IOException {
        assertThat(parse("version https://git-lfs.github.com/spec/v1\noid sha256:abc", "team")).isEmpty();
        assertThat(parse("", "team")).isEmpty();
    }
}
