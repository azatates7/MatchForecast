package com.matchforecast.backendv2.web;

import java.io.IOException;

import com.matchforecast.backendv2.mail.ErrorNotifier;
import jakarta.servlet.FilterChain;
import jakarta.servlet.ServletException;
import jakarta.servlet.http.HttpServletRequest;
import jakarta.servlet.http.HttpServletResponse;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.boot.webmvc.error.ErrorAttributes;
import org.springframework.core.Ordered;
import org.springframework.core.annotation.Order;
import org.springframework.stereotype.Component;
import org.springframework.web.context.request.ServletWebRequest;
import org.springframework.web.filter.OncePerRequestFilter;
import org.springframework.web.util.DisconnectedClientHelper;

/**
 * 5xx ile biten istekleri yöneticiye bildirir; v1'deki ExceptionMiddleware'in bildirim kısmı.
 * - Yakalanmamış hata (500) ve controller'ların 502 / 503 / 504'e çevirdiği hatalar (AI, API-Football). Hatası olmayan 5xx (ör. sağlık ucunun 503'ü) bildirilmez.
 * - İstemcinin bağlantıyı kapatması hata değildir.
 * - Yanıtı değiştirmez. Güvenlik filtrelerindeki hatalar da görülsün diye en dışta çalışır.
 */
@Component
@Order(Ordered.HIGHEST_PRECEDENCE + 10)
public class ErrorNotificationFilter extends OncePerRequestFilter {

    private static final Log LOG = LogFactory.getLog(ErrorNotificationFilter.class);

    private final ErrorNotifier notifier;
    private final ErrorAttributes errors;

    /**
     * @param notifier Hata e-postası
     * @param errors Spring Boot'un istekteki hatayı tutan bileşeni (controller hatayı yanıta çevirmiş olsa da)
     */
    public ErrorNotificationFilter(ErrorNotifier notifier, ErrorAttributes errors) {
        this.notifier = notifier;
        this.errors = errors;
    }

    /**
     * @param request İstek
     * @param response Yanıt
     * @param chain Sonraki filtreler
     * @throws ServletException Zincirdeki hata, olduğu gibi
     * @throws IOException Zincirdeki hata, olduğu gibi
     */
    @Override
    protected void doFilterInternal(HttpServletRequest request, HttpServletResponse response, FilterChain chain) throws ServletException, IOException {
        try {
            chain.doFilter(request, response);
        } catch (ServletException | IOException | RuntimeException ex) {
            // Yakalanmamış hatayı Tomcat loglar.
            report(request, HttpServletResponse.SC_INTERNAL_SERVER_ERROR, ex instanceof ServletException && ex.getCause() != null ? ex.getCause() : ex);

            throw ex;
        }

        if (response.getStatus() >= HttpServletResponse.SC_INTERNAL_SERVER_ERROR) {
            Throwable error = errors.getError(new ServletWebRequest(request));
            if (error != null) {
                LOG.error("HTTP " + response.getStatus() + " " + request.getMethod() + " " + request.getRequestURI(), error);
                report(request, response.getStatus(), error);
            }
        }
    }

    private void report(HttpServletRequest request, int status, Throwable error) {
        if (DisconnectedClientHelper.isClientDisconnectedException(error)) {
            return;
        }

        try {
            notifier.notify(request.getMethod(), request.getRequestURI(), request.getQueryString(), status, error);
        } catch (RuntimeException ex) {
            // Bildirim hatası asıl yanıtı bozmamalı.
            LOG.warn("Error notification could not be queued.", ex);
        }
    }
}
