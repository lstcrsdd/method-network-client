package network.method.client;

import android.util.Base64;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.MalformedURLException;
import java.net.URL;
import java.nio.charset.StandardCharsets;

/**
 * Забор подписки.
 *
 * <p>Тело обычно приходит в base64 — сплошной строкой без переводов строк.
 * Раскодировать надо ДО разбора: общий слой ждёт ссылки, а не основание из
 * букв. Но встречается и открытый список, поэтому решаем по содержимому, а не
 * по вере в формат.
 */
final class Subscriptions {
    private static final int MAX_REDIRECTS = 5;

    private Subscriptions() {}

    /** Только сообщения без URL и тела ответа можно показывать пользователю. */
    static final class Failure extends IOException {
        private Failure(String message) { super(message); }
    }

    static String fetch(String url) throws IOException {
        URL current = destination(null, url);
        for (int redirects = 0; ; redirects++) {
            HttpURLConnection c = (HttpURLConnection) current.openConnection();
            try {
                c.setConnectTimeout(15000);
                c.setReadTimeout(20000);
                c.setUseCaches(false);
                c.setInstanceFollowRedirects(false);
                // Запрос собираем заново без идентификаторов устройства.
                c.setRequestProperty("User-Agent", "Method/1.0 (Android)");
                int code = c.getResponseCode();
                if (code == 300 || code == 301 || code == 302 || code == 303
                        || code == 307 || code == 308) {
                    if (redirects >= MAX_REDIRECTS)
                        throw new Failure("слишком много перенаправлений");
                    current = destination(current, c.getHeaderField("Location"));
                    continue;
                }
                if (code != 200) throw new Failure("подписка ответила " + code);
                try (InputStream in = c.getInputStream()) {
                    return decodeIfBase64(read(in));
                }
            } finally {
                c.disconnect();
            }
        }
    }

    // Проверяем каждый переход, включая HTTP → HTTPS → HTTP. Для исходного
    // HTTP остаются в силе ограничения network_security_config.
    private static URL destination(URL previous, String address) throws Failure {
        String message = previous == null ? "неверный адрес подписки" : "недопустимое перенаправление";
        if (address == null || address.trim().isEmpty()) throw new Failure(message);
        try {
            URL next = new URL(previous, address.trim());
            boolean secure = "https".equalsIgnoreCase(next.getProtocol());
            if ((!secure && !"http".equalsIgnoreCase(next.getProtocol()))
                    || next.getHost().isEmpty() || next.getUserInfo() != null
                    || next.getPort() > 65535
                    || (!secure && previous != null && "https".equalsIgnoreCase(previous.getProtocol())))
                throw new Failure(message);
            return next;
        } catch (MalformedURLException e) {
            throw new Failure(message);
        }
    }

    private static String read(InputStream in) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int n;
        while ((n = in.read(buf)) > 0) {
            if (out.size() + n > 8 * 1024 * 1024)
                throw new Failure("подписка больше 8 МБ");
            out.write(buf, 0, n);
        }
        return new String(out.toByteArray(), StandardCharsets.UTF_8);
    }

    /**
     * Уже ссылки — отдаём как есть. Иначе пробуем base64 и проверяем результат:
     * если после раскодирования ссылок не появилось, значит это был не base64,
     * и подсовывать ядру мусор незачем.
     */
    private static String decodeIfBase64(String body) {
        String trimmed = body.trim();
        if (looksLikeLinks(trimmed)) return trimmed;
        try {
            byte[] raw = Base64.decode(trimmed, Base64.DEFAULT);
            String decoded = new String(raw, StandardCharsets.UTF_8);
            if (looksLikeLinks(decoded)) return decoded;
        } catch (IllegalArgumentException ignored) {
        }
        return trimmed;
    }

    private static boolean looksLikeLinks(String text) {
        return text.contains("hysteria2://") || text.contains("hy2://")
                || text.contains("vless://") || text.contains("trojan://")
                || text.contains("ss://");
    }
}
