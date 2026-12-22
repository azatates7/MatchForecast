package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * V1'deki RefereeRecord.
 *
 * @param referee Hakem
 * @param league Lig (birden çok ligin maçı kullanıldıysa " · " ile)
 * @param matchCategory Bu maçın türü; bilinmiyorsa null
 * @param categories "All" ve maç türüne göre özetler
 */
public record RefereeRecord(String referee, String league, String matchCategory, List<RefereeCategoryStats> categories) {
}
