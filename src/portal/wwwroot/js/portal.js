// RuLink Admin Portal — поведение страниц без инлайн-скриптов (аудит безопасности 01.12.2026, M7).
// Данные в JS попадают только через data-атрибуты (текст), не через JS-строки в атрибутах: Razor кодирует
// атрибуты для HTML, но браузер декодирует сущности ДО выполнения onsubmit="…" — имя группы с кавычкой
// выполнялось бы как скрипт. Подключение: <script src="~/js/portal.js" defer> в _Layout.
(function () {
    'use strict';

    // Подтверждение отправки формы: <form data-confirm="Удалить группу" data-name="<имя>">
    // Текст подтверждения собирается из data-атрибутов (текст, не код), данные в confirm() не интерпретируются.
    document.addEventListener('submit', function (e) {
        var form = e.target.closest('form[data-confirm]');
        if (!form) return;
        var what = form.dataset.confirm || '';
        var name = form.dataset.name || '';
        if (!window.confirm((what + ' ' + name).trim() + '?')) e.preventDefault();
    });

    // /Users: «Изменить при входе» и «Запретить смену пароля» вместе не выбираются — отмеченный флаг блокирует второй
    // (заблокированный чекбокс в форму не отправляется; сервер проверяет то же самое — на случай подделки запроса)
    function syncPasswordFlags() {
        var a = document.getElementById('ChangeAtNextLogin');
        var b = document.getElementById('PasswordChangeDisabled');
        if (!a || !b) return;
        function sync() {
            if (a.checked && b.checked) (a.disabled ? a : b).checked = false;
            b.disabled = a.checked;
            a.disabled = b.checked;
        }
        a.addEventListener('change', sync);
        b.addEventListener('change', sync);
        sync();
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', syncPasswordFlags);
    } else {
        syncPasswordFlags();
    }
})();
