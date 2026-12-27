<div align="center">

# Method

**VPN-клиент, который сам решает, каким путём вести трафик.**

[![Лицензия](https://img.shields.io/badge/лицензия-GPL--3.0--or--later-blue)](LICENSE)
[![Платформы](https://img.shields.io/badge/платформы-macOS%20·%20Android%20·%20Windows-lightgrey)](#состояние)
[![Статус](https://img.shields.io/badge/статус-ранняя%20разработка-orange)](#состояние)

**Русский** · [English](README.en.md)

[Скачать](https://github.com/lstcrsdd/method-network-client/releases) · [Собрать из исходников](BUILDING.md) · [Сообщить об ошибке](https://github.com/lstcrsdd/method-network-client/issues/new/choose)

</div>

---

## Что это

Клиент для **ваших собственных** серверов. Никаких встроенных подписок и чужих
узлов: вставляете свои ссылки или адрес подписки — и работает.

Поддерживаются **Hysteria2**, **VLESS + Reality** (Vision и gRPC), **Trojan**
и **Shadowsocks-2022**.

В Method можно выбрать сервер вручную или доверить выбор клиенту.
На качество связи влияют и сам сервер, и транспорт. Такую пару мы называем **маршрутом**.

## Как сравнивать маршруты

Для примера мы выполнили восемь серий по 20 запросов через каждый
туннель с канала дата-центра. В этой выборке все запросы завершились успешно.

| Узел | Транспорт | Медиана | p95 | Джиттер |
|---|---|---:|---:|---:|
| Финляндия | Reality gRPC | **65 мс** | 135 мс | 19 мс |
| Финляндия | Reality Vision | **209 мс** | 652 мс | 125 мс |
| США | Hysteria2 | 143 мс | 150 мс | 3 мс |
| США | Reality gRPC | 143 мс | 150 мс | **1 мс** |
| США | Reality Vision | 415 мс | 906 мс | 61 мс |
| США | Trojan | 417 мс | 944 мс | 32 мс |

Первые две строки относятся к одной машине в Финляндии. При смене
транспорта медиана задержки выросла с 65 до 209 мс. У двух маршрутов
через США медиана одинакова, а разброс задержки различается. Ваши
результаты будут зависеть от сети и времени измерений.

В [общем ядре](core/method-core/src/score.rs) есть разные критерии
для звонков, веб-страниц, видео и загрузок. Состав доступных измерений
и автоматический выбор зависят от платформы и режима подключения.
Если несколько профилей зависят от одного узла или транспорта, они могут
стать недоступны одновременно. Резервный профиль полезно проверить заранее.

## Как это устроено

```mermaid
flowchart TD
    UI["Интерфейс"] --> PR["Профили и политики"]
    PR --> PE["Policy Engine<br/><i>что должно происходить</i>"]
    HE["Health Engine<br/><i>как себя чувствуют маршруты</i>"] --> RE
    PE --> RE["Routing Engine<br/><i>кто куда привязан сейчас</i>"]
    RE --> TP["Транспорты<br/><i>Hysteria2 · Reality · Trojan · Shadowsocks · direct</i>"]
```

Правила задают, какой трафик идёт через туннель, а какой напрямую.
В режиме нескольких маршрутов ядро может переключать новые соединения
между серверами. При аварии текущим соединениям может потребоваться
повторное подключение.

## Границы приватности

- Оператор сети может видеть адрес VPN-сервера и сам факт соединения.
  Сайт по-прежнему может узнавать вас по аккаунту или cookies.
- У прямых исключений виден обычный внешний IP. Для поиска адреса
  сервера и прямых соединений может использоваться DNS вне туннеля.
- Поставщик подписки получает запросы на её обновление. Настольные
  клиенты передают исходной HTTPS-панели идентификатор устройства
  и могут передавать имя компьютера. Добавляйте только доверенные источники.
- Разрыв туннеля и ручное отключение требуют отдельных проверок. См.
  [проверки перед выпуском](QUALITY.md) и [порядок сообщения о проблемах](SECURITY.md).

## Состояние

| Платформа | Версия в исходниках | Требования |
|---|---|---|
| [Android](android/) | [1.1.3](https://github.com/lstcrsdd/method-network-client/releases/tag/android-v1.1.3) | Android 8+, arm64-v8a |
| [macOS](macos/) | [1.0.4](https://github.com/lstcrsdd/method-network-client/releases/tag/method-macos-v1.0.4) | macOS 14+, Apple Silicon |
| [Windows](windows/) | [1.0.10](https://github.com/lstcrsdd/method-network-client/releases/tag/method-windows-v1.0.10) | Windows 10 1809 и новее, x64 |

**В Android 1.1.0 сменился ключ подписи.** До удаления 1.0.0 сохраните ссылки на подписки и настройки. [Порядок переустановки](android/RELEASE-NOTES.md).

Версия в исходниках может опережать выпуск. В разделе Releases выберите свою
платформу. После установки добавьте ссылку на сервер или подписку. При сообщении
об ошибке уберите из текста и снимков экрана адреса серверов, ссылки и ключи.

## Сборка

[Инструкции по сборке и тестам](BUILDING.md) охватывают все три платформы.
Общий код на Rust лежит в [core](core/). Для запуска отдельно нужен
[sing-box](https://github.com/SagerNet/sing-box) — исполняемый файл на компьютере
или библиотека libbox на Android.

## Авторские права

Copyright (C) 2026 Ковалев Георгий (Kovalyov Georgiy) — см. [COPYRIGHT](COPYRIGHT).

## Лицензия

Код Method распространяется на условиях **GNU GPL версии 3 или более поздней** —
см. [LICENSE](LICENSE).

Method использует ядро [sing-box](https://github.com/SagerNet/sing-box),
запуская его **отдельным процессом** и общаясь с ним по локальному HTTP.
Ядро не входит в этот репозиторий и загружается при первой сборке или запуске.
sing-box распространяется на своих условиях; его авторы к этому проекту
отношения не имеют, и проект никак с ними не аффилирован.

## На чьих плечах

Идея политик поведения сети и групп маршрутов не нова: её в разных видах
реализовали [Mihomo](https://github.com/MetaCubeX/mihomo), Surge и
[Psiphon](https://github.com/Psiphon-Labs/psiphon-tunnel-core). Method
заимствует у них честно и говорит об этом прямо. Новое здесь — выбор маршрута
по способу обхода, а не по задержке узла.

## P.S.

```text
                                        ........
                            .:;=*CwZa$KK&&gDO&HOHKKmoJvr,.
                       '+CU80000MM@WR#OKbaXhhhkhmm&RW0000WKn~.
                    ;CO0N00M@@8DOKahCCT*s*ccvvvc=zvvThmD@0NNNQo:
                 -sO0N0MW@@RUwz;:,'::~;=zzr;r+==cc==+r;~<CXUWNNNK<.
               ra@N0WQR#mCz:.    ....'-,-:~~::,,~:~r~:'    .~zXHMN@z
             ~K000Qmae+:-...'--.-'''..'.''--'--,:''-.....     .,rCDNO:
            CNNBWksvc:,~:~;r;~,',:,,''---,,'',-.   ...''''.. .'.'':oW@*.
           CN0M8r-vr,rv=r;;;~:,,,,,'-,,,,,,,'.'...   ...'.'--,:::~,;CRQh;
          ~0M@8s.;:.~=zz+::;;;~-..-''',:,,~:'........''....-,::::::,;ZQUUJ
          aNM8a'-:-~<cssr,,~r;'.   .......-,'...  ........'-:~:,-,;r'~aRwaJ
         .00RUr.:-:+x*sT<~:~;~,... .   . ..         ....'-'-::~:::=>' rahhK*
         JN#a=.-,:rvusT*c=r~;~;:--..  ........... . ....'~:::~::,-<=;:~sn=hKr
         mNRo:''-rcsJxsz==+~:.',:,-'.........'..... .....-,:~~::::>*vr:;=;=Ka
         gNOhr,;=zCTJTJY=c=r~'..,:,,.......-...''.'''.....'-'-,~:-=Tcr;-:r;XQ;
      :-=N0Dhz*uJ*Jwss*Jsc<<r~-..,''...'..'. ....  .......''-,':~r*z+;r<ccrv&h
     <0aoaQ&moscvzzCz==zz;r-.-,..                  ..........-,-:==>-:+;x=cuhX~
     :N0ZCa&KhTsz*xuC=<<-,,  .'.   .  ....         .. ..         ~=r+zv<vCCxCa$h.
      RWJoZmmwC*z**vuJ*+>sJemRRKdUOKZkoCnr:~r=r~:;r;rcv==c=sJT*=-.-~=**zJZbCoKMN:
      h8C*abkaCYzvCvvob##g$mmehmgW000W#8WmhCT*zzCa$U#M00NNN@KmU#OmY=cx=cJUOa*wNa
      -aU&00XaCJC*JTcvTZUUaoXamaZZmUD##DWWaz~--+Z@0@@WQKaoJoZC==CH8mT+r=zmR$nX8-
       coOKC*aZJ*s*=:..:vCZwCoKDRDhZhmhaDWDv. .CWWKmHHQ00WOmgM0RKKaT=<==Ym@RmK:
       ~oCzccemaC*Tz;,.....    ...':r=;;xZUc   eQoc**zz<+r~,--;;;,  .~cJkamhh<
        saTCeoamXCunT=~'':~~:~;+=<r;:,:~~=v,   vZu=~,:::,::-.'-,,..'.~semn=*n
         JZwXeaUdZJ=r;:..  .'..',-'..  .;<;.   '~C=. .:;;~~;~;~,'';~~rCba=xa-
         ;C*XmaKKhsc+==<;-..         .'~vz;.   -:oJ,          ..-~;,:=CmUme'
          =h#badUZCv<<==r;,-'..'...'~*aZu=:..  '~=eo;...    ..-~r<=cYCemCs.
            ;UmmKXCTszc=>=r;r;,'-,roOK=~=vr.   .-,z*Zac;::~~;;~r+r*noh$Qo=
             $UmdKmZZwoCTJz<+r;<vhKmUUnr:;:    .....rHdC*=<<===c==zTwK@J-
             a&dmbg#DHUahooCszswaC<+*wK@@OZuJTczod#W&hhZeCCuTTnCChm&80Q
             CRUUaoa&RRK$mahhoCn+'..,~;=CKWM00B@WWKCvv+=CoooweZmK#8WQ8k
             ,8UKbonToKUZoweewnv=<r:-'-:;voKD&ZT+:.-,~~~cCoZmUHH&OKamQ+
              YMKKaCz>saaszxCwabHQQDUXCuJTCzvz*z+~r+=uCkCowaKmhZawoa#g.
               CWKUoJ=rJZC=r*ZUZCnoam$mUaXZhha&OD#8W@@@@WRKZscnXCsoO@r
            ,o' s0R$hC==ChJsC*r~:-:~~r~:::;ccr+=vsCCJzcs*z*<+JZo*h8Q+
           JNk   ;R0#ao*CeC*c=r++rvCooXmKDRQ#HUaooJxc+==r<c*oahoKQo.
         ,UNN;     x808UaaZCJz=rr~:;>rr;~,,,':;r+>r~:~;:rzomUmUDw-
       ~aNNNN#      .cON0Q88RKZscr~-,.    '-.  ....,;~;vo&R#ROc.
   .~n#NNNNNNNX        ;m00W888RKmooC*c<;~;+=;:;+rcCnwKQWQW@Jxa='
,zmMNNN000NNNNNo         :o#WWR##R#DO&KKmaXZXamUHOOgR88R#WK~ 'NNN$='
NNNN00000000NNNNC          .=mQ8R&UUKOgD##DQ8WWW8QOKUKg8Qn.   QNNNNN8msr:.
0000000000000NNNNa            -zZ&#HKmmmmmmmKKKK&KmmKR#o,     oNNN0NNNNNNN0QKaeJz=;~-..
000000000000000NNNH              .;skmUKUmKUaa$bmK&UX='       ~NNNN000000NNNNNNNNNNNNN0WR&
0000000000000000N0ND.                .'~>=coQ@8Q#ar.           WNNN00000000000000000NNNNNN
00000000000000000NNNR.                    ~mNNNNN#C=,          =NNN00000000000000000000000
000000000000000000NNNR.                 vRNN000000NNNQY.        ONNN0000000000000000000000
0000000000000000000NNN#.              =QNN0@WWW88##WNNNWr       ,NNNN000000000000000000000
00000000000000000000NNNR.          .sWNNNN00@W8QRQgR0NNB0m:      oNNN000000000000000000000
000000000000000000000NNNO.        ,>JhJwmR0000MW88RR0NXCaR0w.    .0NNN00000000000000000000
```

<p align="center"><b>РКН, не блокируйте!</b></p>
