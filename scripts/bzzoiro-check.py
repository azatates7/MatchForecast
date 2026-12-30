#!/usr/bin/env python3
"""Bzzoiro'dan hangi verilerin gelip hangilerinin gelmediğini gösterir. Yalnızca okur; uygulamaya, veritabanına ve ayarlara dokunmaz.

Kullanım:
  python3 scripts/bzzoiro-check.py                       Süper Lig
  python3 scripts/bzzoiro-check.py --country England --league "Premier League"
  python3 scripts/bzzoiro-check.py --match Galatasaray --date 2027-01-04
                                                         tek maçı arar: Bzzoiro'da var mı, yoksa kupası mı yok (birkaç istek)
  python3 scripts/bzzoiro-check.py --save klasor         ham cevapları da kaydeder (anahtar yazılmaz)

Anahtar çalışınca sorulur, ekranda görünmez ve kaydedilmez. Yaklaşık 20 istek harcar.
"""
import argparse
import datetime as dt
import getpass
import json
import os
import pathlib
import re
import sys
import unicodedata
import urllib.error
import urllib.parse
import urllib.request

BASE = os.environ.get("BZZOIRO_BASE", "https://sports.bzzoiro.com/api/v2/")
MARK = {"ok": "✓ geliyor", "part": "~ kısmen", "none": "✗ yok"}


class Client:
    def __init__(self, key, save):
        self.key, self.save, self.count, self.quota = key, save, 0, None

    def get(self, path, **query):
        """Cevabı döner; kayıt yoksa ya da alınamazsa None (nedeni ekrana yazılır)."""
        url = BASE + path + ("?" + urllib.parse.urlencode(query) if query else "")
        request = urllib.request.Request(url, headers={"Authorization": f"Token {self.key}", "User-Agent": "football-data-check/1.0"})
        self.count += 1
        try:
            with urllib.request.urlopen(request, timeout=20) as response:
                body = json.load(response)
                self.quota = response.headers.get("RateLimit") or self.quota
        except urllib.error.HTTPError as error:
            if error.code in (401, 403):
                sys.exit(f"Bzzoiro anahtarı kabul etmedi (HTTP {error.code}).")

            if error.code == 429:
                sys.exit("Bzzoiro istek hakkı doldu (HTTP 429).")

            print(f"    ! {path}: HTTP {error.code}")

            return None
        except (OSError, ValueError) as error:
            print(f"    ! {path}: {error}")

            return None

        if self.save:
            name = re.sub(r"\W+", "_", path).strip("_") + ("_" + str(self.count) if query else "")
            (self.save / f"{name}.json").write_text(json.dumps(body, ensure_ascii=False, indent=1), encoding="utf-8")

        return body


def plain(text):
    text = unicodedata.normalize("NFKD", (text or "").replace("ı", "i").replace("İ", "I"))

    return "".join(c for c in text if c.isalnum()).lower()


def value(item, path):
    for name in path.split("."):
        item = item.get(name) if isinstance(item, dict) else None

    return item


def filled(x):
    return x is not None and x != "" and x != [] and x != {}


def row(label, state, detail=""):
    print(f"  {MARK[state]:<11} {label:<34} {detail}")


def fields(label, items, names):
    """Kayıtların kaçında alanın dolu olduğunu yazar."""
    if not items:
        row(label, "none", "kayıt yok")

        return

    counts = {title: sum(filled(value(x, path)) for x in items) for title, path in names.items()}
    full = [t for t, n in counts.items() if n == len(items)]
    some = [f"{t} {n}/{len(items)}" for t, n in counts.items() if 0 < n < len(items)]
    empty = [t for t, n in counts.items() if n == 0]
    detail = [f"{len(items)} kayıt"]
    if full:
        detail.append("dolu: " + ", ".join(full))

    if some:
        detail.append("bazılarında: " + ", ".join(some))

    if empty:
        detail.append("BOŞ: " + ", ".join(empty))

    row(label, "none" if len(empty) == len(names) else "part" if empty or some else "ok", " | ".join(detail))


def title(event):
    score = f" {event.get('home_score')}-{event.get('away_score')}" if event.get("status") == "finished" else ""

    return f"{event.get('home_team')} - {event.get('away_team')}{score} ({(event.get('event_date') or '')[:16]} UTC, no {event.get('id')})"


def all_leagues(client, **query):
    leagues, offset = [], 0
    while True:
        page = client.get("leagues/", limit=200, offset=offset, **query)
        if page is None:
            sys.exit("Lig listesi alınamadı; sonuç çıkarılamaz.")

        leagues += page.get("results") or []
        if not page.get("next") or offset >= 1800:
            return leagues

        offset += 200


def find_match(client, team, day, country):
    """Takımın o günlerdeki maçlarını ve ülkenin kupalarını yazar; bulunamayan maçın nedeni buradan anlaşılır."""
    near = client.get("events/", team_name=team, date_from=day - dt.timedelta(days=7), date_to=day + dt.timedelta(days=8), limit=200)
    if near is None:
        sys.exit("Maç listesi alınamadı; sonuç çıkarılamaz.")

    leagues = {x.get("id"): x for x in all_leagues(client, include_inactive="true")}
    events = sorted(near.get("results") or [], key=lambda x: x.get("event_date") or "")
    print(f"\n== '{team}' maçları ({day} öncesi ve sonrası 7 gün) ==")
    for event in events:
        same = "=> " if (event.get("event_date") or "")[:10] == day.isoformat() else "   "
        print(f"{same}{title(event)} | {(leagues.get(event.get('league_id')) or {}).get('name') or 'lig bilinmiyor'} | {event.get('status')}")

    if not events:
        print("   Kayıt yok (takım adının Bzzoiro'daki yazımı farklı olabilir).")

    names = {plain(country), "turkiye" if plain(country) == "turkey" else plain(country)}
    print(f"\n== {country} ligleri ve kupaları ==")
    for league in sorted((x for x in leagues.values() if plain(x.get("country")) in names), key=lambda x: x.get("name") or ""):
        print(f"   {league.get('name')} (no {league.get('id')}{'' if league.get('is_active', True) else ', kapalı'})")

    found = any((e.get("event_date") or "")[:10] == day.isoformat() for e in events)
    print("\nSonuç: " + (f"{day} günü (UTC) maç Bzzoiro'da VAR." if found else f"{day} günü (UTC) bu adla maç Bzzoiro'da YOK."))


def find_league(client, country, name):
    leagues = all_leagues(client)
    in_country = [x for x in leagues if plain(x.get("country")) in (plain(country), "turkiye" if plain(country) == "turkey" else "") and not x.get("is_women")]
    match = sorted((x for x in in_country if plain(name) in plain(x.get("name"))), key=lambda x: len(x["name"]))
    if not match:
        found = ", ".join(sorted(x["name"] for x in in_country)) or "bu ülkeden lig yok"
        sys.exit(f"'{name}' bulunamadı. {country} için gelen ligler: {found}")

    print(f"\n{len(leagues)} lig geliyor. {country}: {', '.join(sorted(x['name'] for x in in_country))}")

    return match[0]


def check_match(client, event):
    path = f"events/{event['id']}/"
    fields("Maç bilgisi", [event], {"hafta": "round_number", "hakem": "referee_id", "stat": "venue_id", "ev hocası": "home_coach.name", "deplasman hocası": "away_coach.name"})
    if event.get("referee_id"):
        fields("Hakem adı", [client.get(f"referees/{event['referee_id']}/") or {}], {"ad": "name", "ülke": "country"})

    if event.get("venue_id"):
        fields("Stat", [client.get(f"venues/{event['venue_id']}/") or {}], {"ad": "name", "şehir": "city"})

    odds = (client.get(path + "odds/") or {}).get("odds") or {}
    fields("Oranlar", [odds] if odds else [], {"1": "home_win", "X": "draw", "2": "away_win", "2,5 üst": "over_25_goals", "2,5 alt": "under_25_goals", "KG var": "btts_yes", "KG yok": "btts_no"})

    lineups = client.get(path + "lineups/") or {}
    status = lineups.get("lineup_status")
    sides = [x for x in (lineups.get("lineups") or {}).values() if isinstance(x, dict)]
    players = [p for s in sides for p in s.get("players") or []]
    state = {"confirmed": "ok", "predicted": "part"}.get(status, "none")
    row("İlk 11", state, {"confirmed": "resmi kadro", "predicted": "yalnızca tahmini kadro (uygulama bunu kullanmaz)"}.get(status, "kadro yok"))
    if players:
        fields("  oyuncular", players, {"ad": "name", "mevki": "position", "forma no": "jersey_number"})
        row("  yedekler", "ok" if any(s.get("substitutes") for s in sides) else "none", f"{sum(len(s.get('substitutes') or []) for s in sides)} oyuncu")

    missing = [p for side in (lineups.get("unavailable_players") or {}).values() for p in side or []]
    row("Eksik oyuncular", "ok" if missing else "none", ", ".join(f"{p.get('name')} ({p.get('status')}: {p.get('reason')})" for p in missing[:4]))
    if event.get("status") != "finished":
        return

    fields("Skor", [event], {"maç sonu": "home_score", "ilk yarı": "home_score_ht"})
    lines = (client.get(path + "commentary/") or {}).get("commentary") or []
    kinds = {"gol": ("goal", "penalty_goal", "own_goal"), "kart": ("yellow_card", "second_yellow_card", "red_card"), "değişiklik": ("substitution",), "VAR": ("var",)}
    counts = {k: sum(x.get("type") in types for x in lines) for k, types in kinds.items()}
    goals = (event.get("home_score") or 0) + (event.get("away_score") or 0)
    row("Maç olayları", "none" if not lines else "ok" if counts["gol"] == goals else "part", ", ".join(f"{n} {k}" for k, n in counts.items()) + f" (skora göre {goals} gol)")

    stats = (client.get(path + "stats/") or {}).get("stats") or {}
    fields("İstatistikler", [x for x in (stats.get("home"), stats.get("away")) if x], {"topa sahip olma": "ball_possession", "şut": "total_shots", "isabetli şut": "shots_on_target",
        "korner": "corner_kicks", "faul": "fouls", "sarı": "yellow_cards", "kırmızı": "red_cards", "ofsayt": "offsides", "xG": "xg.actual"})
    fields("Oyuncu puanları", (client.get(path + "player-stats/") or {}).get("player_stats") or [], {"dakika": "minutes_played", "puan": "rating", "gol": "goals", "asist": "goal_assist"})


def main():
    parser = argparse.ArgumentParser(description="Bzzoiro'dan gelen ve gelmeyen verileri gösterir.")
    parser.add_argument("--country", default="Turkey")
    parser.add_argument("--league", default="Super Lig")
    parser.add_argument("--save", type=pathlib.Path, help="ham cevapların yazılacağı klasör")
    parser.add_argument("--match", metavar="TAKIM", help="tek maçı arar (takım adının bir parçası); --date ile")
    parser.add_argument("--date", type=dt.date.fromisoformat, help="maçın günü (YYYY-AA-GG)")
    args = parser.parse_args()
    if bool(args.match) != bool(args.date):
        parser.error("--match ve --date birlikte verilmeli")

    key = getpass.getpass("Bzzoiro API anahtarı (yazarken görünmez): ").strip()
    if not key:
        sys.exit("Anahtar girilmedi.")

    if args.save:
        args.save.mkdir(parents=True, exist_ok=True)

    client = Client(key, args.save)
    if args.match:
        find_match(client, args.match, args.date, args.country)

        return

    league = find_league(client, args.country, args.league)
    season = league.get("current_season") or {}
    print(f"\n== {league['name']} ({league['country']}), sezon {season.get('name') or season.get('year')} ==")
    today = dt.datetime.now(dt.timezone.utc).date()
    page = client.get("events/", league_id=league["id"], date_from=today - dt.timedelta(days=45), date_to=today + dt.timedelta(days=45), limit=200) or {}
    events = sorted(page.get("results") or [], key=lambda x: x.get("event_date") or "")
    finished = [x for x in events if x.get("status") == "finished"]
    coming = [x for x in events if x.get("status") != "finished" and (x.get("event_date") or "")[:10] >= today.isoformat()]
    row("Fikstür (45 gün önce / sonra)", "ok" if finished and coming else "part" if events else "none", f"{len(finished)} biten, {len(coming)} gelecek maç")

    if season.get("id"):
        table = client.get(f"leagues/{league['id']}/standings/", season_id=season["id"]) or {}
        rows = table.get("standings") or [r for g in (table.get("groups") or {}).values() for r in g]
        fields("Puan durumu", rows, {"sıra": "position", "puan": "pts", "form": "form", "averaj": "gd"})

    for heading, matches in (("Son biten maç", finished[-1:]), ("Sıradaki maç", coming[:1])):
        print(f"\n== {heading} ==")
        if not matches:
            print("  Bu aralıkta maç yok.")
            continue

        print("  " + title(matches[0]))
        check_match(client, matches[0])

    if events:
        event = (finished[-1:] or coming[:1] or events)[0]
        team = event["home_team_id"]
        print(f"\n== Takım: {event['home_team']} ==")
        fields("Kadro", (client.get(f"teams/{team}/squad/") or {}).get("players") or [], {"ad": "name", "mevki": "position", "forma no": "jersey_number"})
        fields("Teknik direktör", [(client.get(f"teams/{team}/") or {}).get("coach") or {}], {"ad": "name", "başlangıç": "since"})
        if event.get("season_id"):
            season_rows = (client.get(f"teams/{team}/player-stats/", season_id=event["season_id"]) or {}).get("players") or []
            fields("Oyuncu sezon istatistikleri", season_rows, {"maç": "matches", "dakika": "minutes", "puan": "avg_rating", "gol": "goals", "asist": "goal_assist"})

    remaining = re.search(r"r=(\d+)", client.quota or "")
    print(f"\n{client.count} istek yapıldı." + (f" Bugün kalan: {remaining[1]}." if remaining else ""))
    if args.save:
        print(f"Ham cevaplar: {args.save.resolve()}")


if __name__ == "__main__":
    main()
