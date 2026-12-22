package com.matchforecast.backendv2.models.request.admin;

import java.util.List;

/**
 * V1'deki UpdateJobScheduleRequest.
 *
 * @param times Saatler ("00:15")
 */
public record UpdateJobScheduleRequest(List<String> times) {
}
