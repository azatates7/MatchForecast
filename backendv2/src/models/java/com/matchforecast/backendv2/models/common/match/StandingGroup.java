package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * @param name Grup adı
 * @param rows Satırlar
 */
public record StandingGroup(String name, List<StandingRow> rows) {
}
