// e-LEDGER: the little bit of JavaScript the pages need.
(function () {
    'use strict';

    // The file name from a Content-Disposition header (filename*=UTF-8''... first, then filename="...").
    function fileNameFrom(header) {
        if (!header) return null;
        const star = /filename\*\s*=\s*UTF-8''([^;]+)/i.exec(header);
        if (star) {
            try { return decodeURIComponent(star[1].trim().replace(/^"|"$/g, '')); } catch { /* fall through */ }
        }
        const plain = /filename\s*=\s*"?([^";]+)"?/i.exec(header);
        return plain ? plain[1].trim() : null;
    }

    function failed(message) {
        return { ok: false, fileName: null, message: message };
    }

    window.amsFinance = {
        // Gets a generated Excel file and saves it, without leaving the page, so the page can
        // show a spinner and then a check or an X. Returns { ok, fileName, message }.
        download: async function (url) {
            let response;
            try {
                response = await fetch(url, { credentials: 'same-origin', cache: 'no-store' });
            } catch {
                return failed('The site couldn\'t be reached. Check the internet connection, then try again.');
            }

            const type = response.headers.get('content-type') || '';
            if (!response.ok || !type.includes('spreadsheetml')) {
                // A redirect means the sign-in ended or a new password is needed first
                if (response.url.includes('/account/password'))
                    return failed('Choose your new password first. Reload the page to continue.');
                if (response.url.includes('/login'))
                    return failed('You were signed out (8 hours without activity, or the account was changed). Reload the page and sign in again.');
                let message = '';
                if (type.startsWith('text/plain')) {
                    try { message = (await response.text()).trim(); } catch { /* use the general message */ }
                }
                return failed(message || `The file couldn't be made (error ${response.status}). Try again. If it keeps happening, tell AMS.`);
            }

            let blob;
            try {
                blob = await response.blob();
            } catch {
                return failed('The download stopped before it finished. Check the internet connection, then try again.');
            }

            const fileName = fileNameFrom(response.headers.get('content-disposition')) || 'e-LEDGER.xlsx';
            const link = document.createElement('a');
            link.href = URL.createObjectURL(blob);
            link.download = fileName;
            link.hidden = true;
            document.body.appendChild(link);
            link.click();
            link.remove();
            setTimeout(() => URL.revokeObjectURL(link.href), 60000);
            return { ok: true, fileName: fileName, message: null };
        },

        // Closes the message box on the sign-in and password pages.
        closeNotice: function (inside) {
            const root = inside.closest('.sm-root');
            if (!root || !root.isConnected) return;   // already closed (Esc or a click outside)
            const next = root.dataset.focusAfter;
            root.remove();
            if (next) document.getElementById(next)?.focus();
        },

        // Sign-in and password forms: spinner on the button, and no second click while it sends.
        busy: function (form) {
            const button = form.querySelector('button[type=submit]');
            if (!button || button.classList.contains('is-busy')) return false;
            button.classList.add('is-busy');
            button.setAttribute('aria-disabled', 'true');
            button.innerHTML = '<span class="spinner-border spinner-border-sm" aria-hidden="true"></span> ' + (button.dataset.busyText || 'Please wait…');
            return true;
        },

        // The ledger card's item list: keeps the chosen item in view after the arrow keys move it.
        reveal: function (list) {
            list?.querySelector('.is-selected')?.scrollIntoView({ block: 'nearest' });
        }
    };

    // The message box on the sign-in and password pages closes by itself (after 3 seconds).
    // Until then it has the keyboard focus, so Esc closes it sooner.
    function startNotices() {
        document.querySelectorAll('.sm-root[data-close-after]:not(.is-timed)').forEach(function (root) {
            root.classList.add('is-timed');
            root.querySelector('.sm-dialog')?.focus();
            setTimeout(function () { window.amsFinance.closeNotice(root); }, Number(root.dataset.closeAfter) || 3000);
        });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', startNotices);
    else startNotices();
    // A click outside the box or Esc closes it sooner. Only these boxes: Blazor closes the ones on the other
    // pages itself, and taking one away here would break that page.
    document.addEventListener('click', function (e) {
        const backdrop = e.target instanceof Element ? e.target.closest('[data-close-notice]') : null;
        if (backdrop) window.amsFinance.closeNotice(backdrop);
    });
    document.addEventListener('keydown', function (e) {
        const notice = e.key === 'Escape' && e.target instanceof Element ? e.target.closest('.sm-root[data-close-after]') : null;
        if (notice) window.amsFinance.closeNotice(notice);
    });

    // The sign-in and password forms (plain HTML pages). These used to be onclick/onsubmit attributes,
    // but the Content-Security-Policy only lets script files run, so they're hooked up here instead.
    document.addEventListener('submit', function (e) {
        const form = e.target instanceof HTMLFormElement && e.target.hasAttribute('data-busy-form') ? e.target : null;
        if (form && !window.amsFinance.busy(form)) e.preventDefault();   // it's already sending
    });
    // The eye button beside the password box on the sign-in page.
    document.addEventListener('click', function (e) {
        const eye = e.target instanceof Element ? e.target.closest('.btn-eye') : null;
        if (!eye) return;
        const input = eye.previousElementSibling;
        const show = input.type === 'password';
        input.type = show ? 'text' : 'password';
        eye.title = show ? 'Hide password' : 'Show password';
        eye.setAttribute('aria-label', eye.title);
        eye.firstElementChild.className = show ? 'bi bi-eye-slash' : 'bi bi-eye';
    });
    // "Show passwords" on the password page: data-show-passwords says which boxes to show (a CSS selector).
    document.addEventListener('change', function (e) {
        const box = e.target;
        if (!(box instanceof HTMLInputElement) || !box.dataset.showPasswords) return;
        document.querySelectorAll(box.dataset.showPasswords).forEach(function (input) { input.type = box.checked ? 'text' : 'password'; });
    });
    // A page that Blazor swaps in without a full load (enhanced navigation)
    window.addEventListener('load', function () { window.Blazor?.addEventListener?.('enhancedload', startNotices); });

    // An item photo that doesn't load (taken out of e-PINS, or the connection dropped) shows a picture icon
    // instead of a broken image. Errors don't bubble, so this listens on the way down.
    document.addEventListener('error', function (e) {
        const img = e.target;
        if (img instanceof HTMLImageElement && img.classList.contains('item-photo')) img.parentElement?.classList.add('is-broken');
    }, true);

    // ---------- dropdowns (Components/Shared/Dropdown.razor) and the item list
    // The arrow keys, Home/End, Page Up/Down, Enter and Space move through the list instead of
    // scrolling the page (the page itself works out what they do).
    const listKeys = ['ArrowDown', 'ArrowUp', 'Home', 'End', 'PageUp', 'PageDown', 'Enter', ' '];
    document.addEventListener('keydown', function (e) {
        const box = e.target instanceof Element ? e.target.closest('.dd-toggle, .pick-list, .row-grip') : null;
        if (!box || box.getAttribute('aria-disabled') === 'true') return;
        const open = box.getAttribute('aria-expanded') === 'true';
        if (listKeys.includes(e.key) || (open && e.key === 'Escape')) e.preventDefault();
    }, true);

    // An open list floats over the page (so a table or a card doesn't cut it off), below its dropdown,
    // or above it when there's more room there. A click or Tab anywhere else closes it.
    const openLists = new Map();   // the dropdown's element -> its .NET object

    function place(root) {
        const toggle = root.querySelector('.dd-toggle');
        const menu = root.querySelector('.dd-menu');
        if (!toggle || !menu) return;
        const box = toggle.getBoundingClientRect();
        const gap = 6, edge = 8, tallest = 320;
        const below = window.innerHeight - box.bottom - gap - edge;
        const above = box.top - gap - edge;
        menu.style.position = 'fixed';
        menu.style.minWidth = box.width + 'px';
        menu.style.maxWidth = (window.innerWidth - 2 * edge) + 'px';
        const wanted = Math.min(menu.scrollHeight, tallest);
        const up = below < wanted && above > below;
        menu.style.maxHeight = Math.max(96, Math.min(tallest, up ? above : below)) + 'px';
        menu.style.top = up ? 'auto' : (box.bottom + gap) + 'px';
        menu.style.bottom = up ? (window.innerHeight - box.top + gap) + 'px' : 'auto';
        menu.style.left = Math.max(edge, Math.min(box.left, window.innerWidth - edge - menu.offsetWidth)) + 'px';
        menu.classList.toggle('is-up', up);
    }

    function reveal(root) {
        root.querySelector('.dd-menu .is-active')?.scrollIntoView({ block: 'nearest' });
    }

    function closeOthers(e) {
        openLists.forEach(function (dotnet, root) {
            if (e.target instanceof Node && root.contains(e.target)) return;
            openLists.delete(root);
            dotnet.invokeMethodAsync('Dismiss').catch(function () { /* the page is closing */ });
        });
    }

    function follow(e) {
        openLists.forEach(function (_, root) {
            if (e && e.target instanceof Node && root.contains(e.target)) return;   // scrolling inside the list itself
            place(root);
        });
    }

    document.addEventListener('pointerdown', closeOthers, true);
    document.addEventListener('focusin', closeOthers, true);
    document.addEventListener('scroll', follow, true);
    window.addEventListener('resize', follow);

    // ---------- ledger card rows (LedgerCardPreview.razor)
    // Dragging a row by its handle, with the mouse or a finger. A line shows where the row will land.
    let card = null;   // the card's .NET object

    window.amsFinance.card = {
        watch: function (dotnet) { card = dotnet; },
        focus: function (id) {
            const element = document.getElementById(id);
            element?.focus();
            if (element instanceof HTMLInputElement) element.select();
        }
    };

    document.addEventListener('pointerdown', function (e) {
        const grip = e.target instanceof Element && e.button === 0 ? e.target.closest('.row-grip') : null;
        if (!grip || !card) return;
        const row = grip.closest('tr');
        const rows = [...row.parentElement.querySelectorAll('tr[data-key]')];
        let next = row;   // the row it will land above (null: the bottom of the card)
        const stays = () => next === row || next === row.nextElementSibling;

        function mark(isDragging) {
            rows.forEach(function (r) { r.classList.remove('is-drop-above', 'is-drop-below'); });
            row.classList.toggle('is-dragged', isDragging);
            if (!isDragging || stays()) return;
            if (next) next.classList.add('is-drop-above');
            else rows[rows.length - 1].classList.add('is-drop-below');
        }
        function move(e) {
            next = rows.find(function (r) {
                const box = r.getBoundingClientRect();
                return e.clientY < box.top + box.height / 2;
            }) ?? null;
            mark(true);
            if (e.clientY < 60) window.scrollBy(0, -12);
            else if (e.clientY > window.innerHeight - 60) window.scrollBy(0, 12);
        }
        function stop(e) {
            mark(false);
            grip.removeEventListener('pointermove', move);
            grip.removeEventListener('pointerup', stop);
            grip.removeEventListener('pointercancel', stop);
            if (e.type === 'pointerup' && !stays())
                card?.invokeMethodAsync('Drop', row.dataset.key, next?.dataset.key ?? null).catch(function () { /* the page is closing */ });
        }
        grip.setPointerCapture(e.pointerId);
        grip.addEventListener('pointermove', move);
        grip.addEventListener('pointerup', stop);
        grip.addEventListener('pointercancel', stop);
    });

    // Enter in a box of an open row: keep the value and close the row.
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement) || !e.target.classList.contains('xl-input')) return;
        e.target.blur();   // sends the value first
        e.target.closest('tr').querySelector('.row-done').click();
    });

    window.amsFinance.dd = {
        open: function (root, dotnet) {
            if (!root) return;
            openLists.set(root, dotnet);
            place(root);
            reveal(root);
        },
        close: function (root) {
            openLists.delete(root);
        },
        reveal: function (root) {
            if (root) reveal(root);
        }
    };
})();
