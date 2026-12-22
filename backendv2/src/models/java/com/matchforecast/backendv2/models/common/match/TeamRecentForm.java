package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * V1'deki TeamRecentForm.
 *
 * @param team Takım
 * @param last Bu maçtan önceki son 5 maç, en yeni önce
 */
public record TeamRecentForm(String team, List<TeamRecentMatch> last) {
}
