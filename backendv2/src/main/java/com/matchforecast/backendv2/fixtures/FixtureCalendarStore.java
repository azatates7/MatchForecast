package com.matchforecast.backendv2.fixtures;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.nio.file.attribute.FileTime;
import java.util.Optional;

import com.matchforecast.backendv2.config.FixtureCalendarProperties;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.FixtureCalendar;
import com.fasterxml.jackson.annotation.JsonInclude;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Component;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Fikstür dosyası; v1'deki FixtureCalendarStore ile aynı kurallar.
 * Okunan dosya bellekte tutulur, dosyanın değişme zamanı farklıysa yeniden okunur (v1 ya da elle değiştirilmiş dosya da hemen geçerli olur).
 */
@Component
public class FixtureCalendarStore {

    private static final Log LOG = LogFactory.getLog(FixtureCalendarStore.class);

    private final Path file;
    private final JsonMapper json;
    private FixtureCalendar calendar;
    private FileTime loadedVersion;

    /**
     * @param properties Fikstür ayarları (dosya yolu)
     * @param json JSON eşleyici
     */
    public FixtureCalendarStore(FixtureCalendarProperties properties, JsonMapper json) {
        this.file = Path.of(properties.path()).toAbsolutePath();
        // Boş alanlar v1'deki gibi yazılmaz.
        this.json = json.rebuild().changeDefaultPropertyInclusion(value -> value.withValueInclusion(JsonInclude.Include.NON_NULL)).build();
    }

    /**
     * @return Kayıtlı fikstür (saatler İstanbul'a göre); dosya yoksa ya da okunamazsa boş
     */
    public synchronized Optional<FixtureCalendar> read() {
        if (!Files.exists(file)) {
            return Optional.empty();
        }

        try {
            FileTime version = Files.getLastModifiedTime(file);
            if (calendar == null || !version.equals(loadedVersion)) {
                FixtureCalendar read = json.readValue(Files.readString(file, StandardCharsets.UTF_8), FixtureCalendar.class);
                calendar = new FixtureCalendar(read.updatedAt(), read.from(), read.to(), read.missingDays(),
                    read.matches().stream().map(match -> match.withKickoffIn(MatchProvider.ISTANBUL)).toList());
                loadedVersion = version;
            }

            return Optional.of(calendar);
        } catch (IOException | JacksonException ex) {
            LOG.warn("Fixture calendar " + file + " could not be read.", ex);

            return Optional.empty();
        }
    }

    /**
     * Dosyayı yazar; önce geçici dosyaya yazıldığı için yarım dosya okunmaz.
     *
     * @param updated Yeni fikstür
     * @throws UncheckedIOException Dosya yazılamazsa
     */
    public synchronized void write(FixtureCalendar updated) {
        try {
            Files.createDirectories(file.getParent());
            Path temporary = file.resolveSibling(file.getFileName() + ".tmp");
            Files.writeString(temporary, json.writeValueAsString(updated), StandardCharsets.UTF_8);
            Files.move(temporary, file, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
            calendar = null;
        } catch (IOException ex) {
            throw new UncheckedIOException("Fixture calendar " + file + " could not be written.", ex);
        }
    }
}
