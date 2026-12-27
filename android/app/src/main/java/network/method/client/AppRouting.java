package network.method.client;

import java.util.Set;

/** Применяем один снимок правил. Нулевая выборка не должна превращаться в полный VPN. */
final class AppRouting {
    interface Builder {
        boolean allow(String pkg) throws Exception;
        boolean exclude(String pkg) throws Exception;
    }

    static void apply(boolean only, Set<String> packages, String self, Builder builder) throws Exception {
        if (!only && !builder.exclude(self))
            throw new IllegalStateException("не удалось исключить клиент из туннеля");
        int applied = 0;
        for (String pkg : packages) {
            if (self.equals(pkg)) continue;
            if (only ? builder.allow(pkg) : builder.exclude(pkg)) applied++;
        }
        if (only && applied == 0)
            throw new IllegalStateException("выберите хотя бы одно установленное приложение");
    }
}
