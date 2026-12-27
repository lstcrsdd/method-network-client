package network.method.client;

import java.io.File;
import java.io.IOException;
import org.json.JSONArray;
import org.json.JSONObject;
import java.util.*;

final class PreferredRoutes {
    private static final String PRIMARY = "R0";
    private int misses;
    private final Map<String,String> hosts = new HashMap<>();
    interface Select { boolean choose(String lane, String member) throws Exception; }
    static boolean manual(String tag) { return PRIMARY.equals(tag); }
    boolean confirming(String tag) { return manual(tag) && misses > 0; }

    private static List<String> members(JSONObject o, String key) {
        List<String> result = new ArrayList<>();
        JSONArray v = o.optJSONArray(key);
        for (int i = 0; v != null && i < v.length(); i++) result.add(v.optString(i));
        return result;
    }

    void configure(JSONObject config, boolean pinned, File cacheDir) throws Exception {
        JSONArray outs = config.getJSONArray("outbounds");
        String group = null;
        for (int i = 0; i < outs.length(); i++) {
            JSONObject o = outs.getJSONObject(i);
            if (o.has("server")) hosts.put(o.optString("tag"), o.optString("server"));
            if (!o.optString("tag").startsWith("AX.") || !"urltest".equals(o.optString("type"))) continue;
            o.put("interval", "30s");
            List<String> routes = members(o, "outbounds");
            if (pinned && routes.contains(PRIMARY)) {
                group = o.getString("tag");
                if (routes.size() > 1) {
                    routes.remove(PRIMARY);
                    o.put("outbounds", new JSONArray(routes));
                }
            }
        }
        if (group == null) return;

        // libbox включает кэш даже без cache_file. При запуске selector сначала
        // читает сохранённый резерв и только потом default. После остановки
        // предыдущего туннеля даём ручному выбору отдельный чистый кэш.
        // Кэш автовыбора и историю замеров движка не трогаем.
        File manualCache = new File(cacheDir, "method-manual-selector.db");
        if (manualCache.exists() && !manualCache.delete())
            throw new IOException("не удалось сбросить кэш ручного выбора");
        config.getJSONObject("experimental").put("cache_file", new JSONObject()
                .put("enabled", true).put("path", manualCache.getAbsolutePath()));

        for (int i = 0; i < outs.length(); i++) {
            JSONObject o = outs.getJSONObject(i);
            if (!"selector".equals(o.optString("type")) || !o.optString("tag").startsWith("L.")) continue;
            if (!members(o, "outbounds").contains(group)) continue;
            // Первым идёт явно выбранный узел. Полосы с запретом этой оси не меняются.
            o.getJSONArray("outbounds").put(PRIMARY);
            o.put("default", PRIMARY);
        }
    }

    static Set<String> currentMembers(JSONObject proxies, List<String> lanes) {
        for (String lane : lanes) {
            JSONObject o = proxies.optJSONObject(lane);
            if (o != null && manual(o.optString("now"))) return Collections.singleton(PRIMARY);
        }
        return Collections.emptySet();
    }

    void reconcile(JSONObject proxies, List<String> lanes, Map<String,Integer> samples, Select select)
            throws Exception {
        if (currentMembers(proxies, lanes).isEmpty()) { misses = 0; return; }
        Integer ok = samples.get(PRIMARY);
        if (ok == null) return; // Локальный API не успел вернуть результат.
        if (ok >= 0) { misses = 0; return; }
        if (++misses < 2) return;
        for (String lane : lanes) {
            JSONObject o = proxies.optJSONObject(lane);
            if (o == null || !manual(o.optString("now"))) continue;
            String best = null;
            int ms = Integer.MAX_VALUE;
            for (String axis : members(o, "all")) {
                if (!axis.startsWith("AX.")) continue;
                JSONObject candidate = proxies.optJSONObject(axis);
                if (candidate == null || manual(candidate.optString("now"))) continue;
                Integer delay = samples.get(axis);
                if (delay == null || delay < 0) continue;
                String host = hosts.get(candidate.optString("now"));
                int cost = delay + (host == null || host.equals(hosts.get(PRIMARY)) ? 100000 : 0);
                if (cost < ms) { best = axis; ms = cost; }
            }
            if (best != null) select.choose(lane, best);
        }
    }
}
