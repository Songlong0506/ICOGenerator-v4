      // ---- Social kit: feed, chat, profile (blocks of the same names) ----
      // Runs after runtime.js in the same scope: reads the store (pocStore, rtRecords, rtMeta…) and keeps the three
      // social blocks alive the way a social network behaves, not the way an admin table does:
      //   - feed: relative times ("5 m", "3 h"), Like toggles and the six-reaction picker (hover / long press), Comment
      //     focuses the "Write a comment…" box, Enter adds a real comment record under the post, Reply nests it, "View N
      //     more comments" unfolds, Share reposts the post on top when the model has a shared-post reference, the
      //     composer opens the create-post form, "Show hidden posts" reveals removed / hidden ones; a post added, moved
      //     or removed in the store is redrawn as a card;
      //   - chat: switching conversations (back arrow on a phone), search, Enter sends a message record, the
      //     conversation moves to the top with "You: …";
      //   - profile: the people directory switches the page, search, tabs, a profile edited in the store refreshes.
      // Every block carries its field keys in a data attribute (data-feed / data-chat / data-profile) written by the
      // renderer, so nothing here guesses which field is the author or the text.
      function soSpec(el, attr) {
        if (!el.__soSpec) { try { el.__soSpec = JSON.parse(el.getAttribute(attr) || '{}'); } catch (err) { el.__soSpec = {}; } }
        return el.__soSpec;
      }
      function soTone(text) {
        var sum = 0, s = String(text || '');
        for (var i = 0; i < s.length; i++) sum += s.charCodeAt(i);
        return sum % 6;
      }
      function soAvatar(name, extra) {
        return '<span class="avatar feed-avatar' + (extra || '') + '" aria-hidden="true">' + rtEsc(name ? rtInitials(name) : '?') + '</span>';
      }
      function soMe() { return rtWho() || 'You'; }
      // "Just now", "5 m", "3 h", "2 d", then the date — what a feed shows instead of a timestamp.
      function soAgo(raw) {
        var s = String(raw || ''), d = new Date(s.length === 10 ? s + 'T00:00' : s);
        if (!s || isNaN(d.getTime())) return s;
        var min = Math.round((Date.now() - d.getTime()) / 60000);
        if (min < 1 && min > -1) return 'Just now';
        if (min > 0 && min < 60) return min + ' m';
        if (min > 0 && min < 1440) return Math.round(min / 60) + ' h';
        if (min > 0 && min < 7 * 1440) return Math.round(min / 1440) + ' d';
        try { return d.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric' }); }
        catch (err) { return s.slice(0, 10); }
      }
      function soTimes(root) {
        rtAll$(root, 'time.feed-time[datetime]').forEach(function (t) {
          if (!t.title) t.title = t.textContent;
          t.textContent = soAgo(t.getAttribute('datetime'));
        });
        // Day separators of a conversation: "Today", "Yesterday", then "Thu, 17 Dec" — like a messenger.
        rtAll$(root, '.chat-day[data-day]').forEach(function (el) {
          var d = new Date(el.getAttribute('data-day') + 'T00:00'), today = new Date();
          if (isNaN(d.getTime())) return;
          today.setHours(0, 0, 0, 0);
          var days = Math.round((today.getTime() - d.getTime()) / 86400000);
          try {
            el.textContent = days === 0 ? 'Today' : days === 1 ? 'Yesterday'
              : d.toLocaleDateString('en-GB', { weekday: 'short', day: 'numeric', month: 'short', year: d.getFullYear() === today.getFullYear() ? undefined : 'numeric' });
          } catch (err) { /* keep the date as rendered */ }
        });
      }

      // ================================================================ feed
      var soReactions = [['Like', '👍'], ['Love', '❤️'], ['Haha', '😆'], ['Wow', '😮'], ['Sad', '😢'], ['Angry', '😡']];
      function soEmoji(name) {
        for (var i = 0; i < soReactions.length; i++) if (rtSame(soReactions[i][0], name)) return soReactions[i][1];
        return '👍';
      }
      function soFeedLive(feed, state) {
        var live = soSpec(feed, 'data-feed').live || [];
        return !live.length || !state || live.some(function (s) { return rtSame(s, state); });
      }
      function soFeedFilter(feed) {
        var all = feed.querySelector('[data-feed-all]');
        var every = !!(all && all.checked), hidden = 0;
        rtAll$(feed, '.feed-card').forEach(function (card) {
          var live = soFeedLive(feed, card.getAttribute('data-state'));
          if (!live) hidden++;
          card.hidden = !(every || live);
        });
        var count = feed.querySelector('.feed-hidden-count');
        if (count) count.textContent = hidden;
      }
      function soPostKey(feed, id) {
        var e = feed.getAttribute('data-poc-entity'), s = soSpec(feed, 'data-feed'), rec = pocStore.get(e, id);
        return rec && s.key ? rtRaw(rec[s.key]) || id : id;
      }
      function soPostHead(feed, rec) {
        var s = soSpec(feed, 'data-feed'), e = feed.getAttribute('data-poc-entity');
        var who = s.author ? rtRaw(rec[s.author]) : '', state = s.status ? rtRaw(rec[s.status]) : '';
        var html = '<header class="feed-head">' + soAvatar(who) + '<div class="feed-who"><div class="feed-line"><span class="feed-author">'
          + rtEsc(who || rtKeyText(e, rec)) + '</span>';
        var g = s.group ? rtRaw(rec[s.group]) : '';
        if (g) {
          var gf = rtField(e, s.group), title = gf && gf.reference ? rtRefTitle(gf.reference, g) : '';
          html += '<span class="feed-in"><i class="bi bi-caret-right-fill" aria-hidden="true"></i>' + rtEsc(title || g) + '</span>';
        }
        html += '</div><div class="feed-sub">';
        if (s.pinned && /^(true|1|yes)$/i.test(rtRaw(rec[s.pinned]))) html += '<span class="feed-pin"><i class="bi bi-pin-angle-fill" aria-hidden="true"></i>' + (/official/i.test((rtField(e, s.pinned) || {}).name || '') ? 'Official' : 'Pinned') + '</span>';
        var at = s.posted ? rtRaw(rec[s.posted]) : '';
        if (at) html += '<time class="feed-time" datetime="' + rtEsc(at) + '">' + rtEsc(soAgo(at)) + '</time>';
        var aud = s.audience ? rtRaw(rec[s.audience]) : '';
        if (aud) {
          var icons = s.audienceIcons || {}, icon = 'globe2';
          for (var k in icons) if (rtSame(k, aud)) icon = icons[k];
          html += '<i class="bi bi-' + icon + ' feed-audience" role="img" aria-label="' + rtEsc(aud) + '" title="' + rtEsc(aud) + '"></i>';
        }
        if (state && !soFeedLive(feed, state)) html += rtBadge(e, state);
        return html + '</div></div>';
      }
      function soPostBody(feed, rec) {
        var s = soSpec(feed, 'data-feed'), e = feed.getAttribute('data-poc-entity'), html = '';
        var text = s.content ? rtRaw(rec[s.content]) : '';
        if (text) html += '<div class="feed-text">' + rtEsc(text) + '</div>';
        var origin = s.shared ? rtRaw(rec[s.shared]) : '';
        if (origin) {
          var o = (rtRecords[e] || []).filter(function (r) { return rtSame(r.id, origin) || (s.key && rtSame(rtRaw(r[s.key]), origin)); })[0];
          html += '<div class="feed-shared">' + (o
            ? '<div class="feed-line">' + soAvatar(s.author ? rtRaw(o[s.author]) : '', ' feed-avatar-sm') + '<span class="feed-author">' + rtEsc(s.author ? rtRaw(o[s.author]) : '')
              + '</span></div><div class="feed-text">' + rtEsc(s.content ? rtRaw(o[s.content]) : rtKeyText(e, o)) + '</div>'
            : '<div class="feed-text">' + rtEsc(origin) + '</div>') + '</div>';
        }
        var files = s.media ? rtRaw(rec[s.media]).split(/[,;]/).map(function (x) { return x.trim(); }).filter(Boolean) : [];
        if (files.length) {
          var shown = files.slice(0, 4);
          html += '<div class="feed-media feed-media-' + shown.length + '">' + shown.map(function (f, i) {
            return '<div class="feed-photo gal-tone-' + soTone(f) + '" title="' + rtEsc(f) + '"><i class="bi bi-image" aria-hidden="true"></i>'
              + (i === shown.length - 1 && files.length > shown.length ? '<span class="feed-photo-more">+' + (files.length - shown.length) + '</span>' : '') + '</div>';
          }).join('') + '</div>';
        }
        return html;
      }
      // A card for a post the store just got (a new post, a share): same parts as the renderer's card, the "…" menu
      // and the Like / Comment / Share bar copied from the block's <template data-poc-row-actions>.
      function soNewCard(feed, rec) {
        var s = soSpec(feed, 'data-feed'), state = s.status ? rtRaw(rec[s.status]) : '';
        var card = document.createElement('article');
        card.className = 'feed-card is-new';
        card.setAttribute('data-id', rec.id);
        if (state) card.setAttribute('data-state', state);
        card.innerHTML = soPostHead(feed, rec) + '</header>' + soPostBody(feed, rec)
          + '<div class="feed-stats"><span class="feed-reacts" data-feed-reacts></span><span class="feed-counts"></span></div>';
        var tpl = feed.querySelector('template[data-poc-row-actions]');
        if (tpl) {
          var parts = tpl.content.cloneNode(true), more = parts.querySelector('.feed-more'), bar = parts.querySelector('.feed-bar');
          if (more) card.querySelector('.feed-head').appendChild(more);
          if (bar) card.appendChild(bar);
        }
        if (s.comments) card.insertAdjacentHTML('beforeend', '<div class="feed-comments"><ul class="feed-thread"></ul><form class="feed-reply-box" data-feed-comment-form>'
          + '<span class="avatar feed-avatar is-self feed-avatar-sm" aria-hidden="true"><i class="bi bi-person-fill"></i></span><input class="form-control form-control-sm" type="text" name="comment" placeholder="Write a comment…" aria-label="Write a comment" autocomplete="off" data-no-toast>'
          + '<button type="submit" class="feed-send" aria-label="Post comment" title="Post comment" data-no-toast><i class="bi bi-send-fill" aria-hidden="true"></i></button></form></div>');
        rtApplyWhen(card, state);
        return card;
      }
      function soRefreshCard(feed, card, rec) {
        var s = soSpec(feed, 'data-feed'), state = s.status ? rtRaw(rec[s.status]) : '';
        if (state) card.setAttribute('data-state', state);
        var head = card.querySelector('.feed-head'), more = head && head.querySelector('.feed-more');
        if (head) {
          head.innerHTML = soPostHead(feed, rec).replace('<header class="feed-head">', '');
          if (more) head.appendChild(more);
        }
        var text = card.querySelector(':scope > .feed-text');
        if (text && s.content) text.textContent = rtRaw(rec[s.content]);
        rtApplyWhen(card, state);
      }
      function soCommentHtml(feed, rec) {
        var c = soSpec(feed, 'data-feed').comments || {}, who = c.author ? rtRaw(rec[c.author]) : '', at = c.posted ? rtRaw(rec[c.posted]) : '';
        return '<li class="feed-comment" data-id="' + rtEsc(rec.id) + '">' + soAvatar(who, ' feed-avatar-sm') + '<div class="feed-comment-main"><div class="feed-bubble"><span class="feed-author">'
          + rtEsc(who || 'You') + '</span> ' + rtEsc(c.text ? rtRaw(rec[c.text]) : '') + '</div><div class="feed-cmeta">'
          + (at ? '<time class="feed-time" datetime="' + rtEsc(at) + '">' + rtEsc(soAgo(at)) + '</time>' : '')
          + '<button type="button" class="feed-link" data-feed-reply data-no-toast>Reply</button></div></div></li>';
      }
      function soCommentCount(card, delta) {
        var counts = card.querySelector('.feed-counts');
        if (!counts) return;
        var btn = counts.querySelector('[data-feed-show-comments]');
        var n = (btn ? parseInt(btn.textContent, 10) || 0 : 0) + delta;
        if (!btn) {
          counts.insertAdjacentHTML('afterbegin', '<button type="button" class="feed-count-btn" data-feed-show-comments data-no-toast></button>');
          btn = counts.querySelector('[data-feed-show-comments]');
        }
        btn.textContent = n + (n === 1 ? ' comment' : ' comments');
      }
      function soAddComment(feed, rec) {
        var c = soSpec(feed, 'data-feed').comments;
        if (!c) return;
        var link = rtRaw(rec[c.link]);
        var card = rtAll$(feed, '.feed-card').filter(function (k) { return rtSame(k.getAttribute('data-id'), link) || rtSame(soPostKey(feed, k.getAttribute('data-id')), link); })[0];
        if (!card) return;
        var parentKey = c.parent ? rtRaw(rec[c.parent]) : '';
        var parent = parentKey ? rtAll$(card, '.feed-comment').filter(function (li) {
          var pr = pocStore.get(c.entity, li.getAttribute('data-id')), pm = rtMeta(c.entity) || {};
          return rtSame(li.getAttribute('data-id'), parentKey) || (pr && pm.key && rtSame(rtRaw(pr[pm.key]), parentKey));
        })[0] : null;
        var list = card.querySelector('.feed-comments > .feed-thread');
        if (parent) {
          var main = parent.querySelector(':scope > .feed-comment-main');
          list = main.querySelector(':scope > .feed-replies');
          if (!list) { main.insertAdjacentHTML('beforeend', '<ul class="feed-thread feed-replies"></ul>'); list = main.querySelector(':scope > .feed-replies'); }
        }
        if (!list) return;
        list.insertAdjacentHTML('beforeend', soCommentHtml(feed, rec));
        soCommentCount(card, 1);
      }
      // Reactions are kept on the card: the renderer's count is the base, the viewer's reaction adds one. With a
      // reaction object in the model the reaction is also a store record (reports and dashboards count it).
      function soSetReaction(feed, card, name) {
        var btn = card.querySelector('.feed-bar [data-feed-act="like"]');
        if (!btn) return;
        var s = soSpec(feed, 'data-feed');
        var reacts = card.querySelector('[data-feed-reacts]');
        if (reacts && reacts.getAttribute('data-base') == null) {
          var cnt = reacts.querySelector('.feed-react-count');
          reacts.setAttribute('data-base', cnt ? cnt.textContent : '0');
          reacts.setAttribute('data-base-emojis', rtAll$(reacts, '.feed-emojis span').map(function (x) { return x.textContent; }).join('|'));
        }
        if (s.reactions) {
          var mine = card.getAttribute('data-my-reaction-id');
          if (mine) { pocStore.remove(s.reactions.entity, mine); card.removeAttribute('data-my-reaction-id'); }
          if (name) {
            var values = {};
            values[s.reactions.link] = soPostKey(feed, card.getAttribute('data-id'));
            values[s.reactions.type] = name;
            var added = pocStore.add(s.reactions.entity, values);
            if (added) card.setAttribute('data-my-reaction-id', added.id);
          }
        }
        if (name) card.setAttribute('data-my-reaction', name); else card.removeAttribute('data-my-reaction');
        btn.classList.toggle('is-on', !!name);
        if (name) btn.setAttribute('data-reaction', name); else btn.removeAttribute('data-reaction');
        var icon = btn.querySelector(':scope > .bi, :scope > .feed-act-emoji');
        if (icon) icon.outerHTML = name && name !== 'Like' ? '<span class="feed-act-emoji" aria-hidden="true">' + soEmoji(name) + '</span>'
          : '<i class="bi bi-hand-thumbs-up' + (name ? '-fill' : '') + '" aria-hidden="true"></i>';
        var word = btn.querySelector('.feed-act-word');
        if (word) word.textContent = name || 'Like';
        if (reacts) {
          var base = parseInt(reacts.getAttribute('data-base'), 10) || 0, emojis = (reacts.getAttribute('data-base-emojis') || '').split('|').filter(Boolean);
          if (name && emojis.indexOf(soEmoji(name)) < 0) emojis.unshift(soEmoji(name));
          var total = base + (name ? 1 : 0);
          reacts.innerHTML = total ? '<span class="feed-emojis" aria-hidden="true">' + emojis.slice(0, 3).map(function (x) { return '<span>' + x + '</span>'; }).join('')
            + '</span><span class="feed-react-count">' + (name ? (total === 1 ? 'You' : 'You and ' + (total - 1) + (total - 1 === 1 ? ' other' : ' others')) : total) + '</span>' : '';
        }
      }
      function soFeedOf(el) { return el.closest && el.closest('.feed[data-feed]'); }

      document.addEventListener('click', function (ev) {
        if (!rtOn || !ev.target.closest) return;
        var t = ev.target, feed = soFeedOf(t);
        if (!feed) return;
        var card = t.closest('.feed-card');
        var pick = t.closest('[data-feed-react]');
        if (pick && card) {
          ev.preventDefault(); ev.stopPropagation();
          var act = pick.closest('.feed-act');
          if (act) act.classList.remove('is-picking');
          soSetReaction(feed, card, pick.getAttribute('data-feed-react'));
          return;
        }
        var act2 = t.closest('[data-feed-act]');
        if (act2 && card) {
          var role = act2.getAttribute('data-feed-act');
          if (role === 'like') { soSetReaction(feed, card, card.getAttribute('data-my-reaction') ? '' : 'Like'); return; }
          if (role === 'comment') {
            rtAll$(card, '.feed-comment[hidden]').forEach(function (li) { li.hidden = false; });
            var more = card.querySelector('[data-feed-more-comments]');
            if (more) more.remove();
            var box = card.querySelector('[data-feed-comment-form] input');
            if (box) box.focus();
            return;
          }
          if (role === 'share') {
            var s = soSpec(feed, 'data-feed'), e = feed.getAttribute('data-poc-entity');
            if (s.shared && act2.getAttribute('data-poc-kind') === 'create') {
              var values = {}, src = pocStore.get(e, card.getAttribute('data-id'));
              values[s.shared] = soPostKey(feed, card.getAttribute('data-id'));
              if (s.audience && src) values[s.audience] = src[s.audience];
              if (s.author) values[s.author] = soMe();
              pocStore.add(e, values);
              toast('Shared to your feed');
            } else toast((act2.getAttribute('title') || 'Share') + ' — shared');
            return;
          }
        }
        if (t.closest('[data-feed-compose]')) {
          var real = feed.querySelector('.feed-composer-actions [data-poc-action]');
          if (real) real.click();
          return;
        }
        if (t.closest('[data-feed-more-comments]') || t.closest('[data-feed-show-comments]')) {
          if (!card) return;
          rtAll$(card, '.feed-comment[hidden]').forEach(function (li) { li.hidden = false; });
          var mb = card.querySelector('[data-feed-more-comments]');
          if (mb) mb.remove();
          return;
        }
        var reply = t.closest('[data-feed-reply]');
        if (reply && card) {
          var li = reply.closest('.feed-comment'), form = card.querySelector('[data-feed-comment-form]');
          if (!form || !li) return;
          var top = li.parentElement && li.parentElement.classList.contains('feed-replies') ? li.parentElement.closest('.feed-comment') : li;
          form.setAttribute('data-parent', top.getAttribute('data-id'));
          var input = form.querySelector('input');
          var name = (li.querySelector('.feed-author') || {}).textContent || '';
          input.placeholder = 'Reply to ' + name + '…';
          input.focus();
          return;
        }
        var story = t.closest('[data-feed-story]');
        if (story) {
          var se = story.closest('[data-feed-stories]').getAttribute('data-feed-stories');
          if (!window.pocShowRecord || !pocShowRecord(se, story.getAttribute('data-id'))) toast('Story');
        }
      });
      // Long press on Like (touch) opens the reaction picker, like a phone app.
      var soPress = null;
      document.addEventListener('pointerdown', function (ev) {
        var like = rtOn && ev.pointerType === 'touch' && ev.target.closest && ev.target.closest('.feed [data-feed-act="like"]');
        if (!like) return;
        soPress = setTimeout(function () { like.classList.add('is-picking'); }, 450);
      });
      document.addEventListener('pointerup', function () { if (soPress) { clearTimeout(soPress); soPress = null; } });
      document.addEventListener('submit', function (ev) {
        var form = rtOn && ev.target.closest && ev.target.closest('.feed [data-feed-comment-form]');
        if (!form) return;
        ev.preventDefault();
        var feed = soFeedOf(form), card = form.closest('.feed-card'), input = form.querySelector('input');
        var text = (input.value || '').trim(), c = soSpec(feed, 'data-feed').comments;
        if (!text || !c || !card) return;
        var values = {};
        values[c.link] = soPostKey(feed, card.getAttribute('data-id'));
        if (c.text) values[c.text] = text;
        if (c.author) values[c.author] = soMe();
        var parentId = form.getAttribute('data-parent');
        if (c.parent && parentId) {
          var pm = rtMeta(c.entity) || {}, pr = pocStore.get(c.entity, parentId);
          values[c.parent] = pr && pm.key ? rtRaw(pr[pm.key]) || parentId : parentId;
        }
        pocStore.add(c.entity, values);
        input.value = '';
        input.placeholder = 'Write a comment…';
        form.removeAttribute('data-parent');
      });
      document.addEventListener('change', function (ev) {
        var all = rtOn && ev.target.closest && ev.target.closest('.feed [data-feed-all]');
        if (all) soFeedFilter(soFeedOf(all));
      });

      // ================================================================ chat
      function soChatOf(el) { return el.closest && el.closest('.chat[data-chat]'); }
      function soThreadKey(chat, rec) {
        var s = soSpec(chat, 'data-chat');
        if (!s.group) return 'all';
        if (s.byPerson && s.sender && s.me && !rtSame(rtRaw(rec[s.sender]), s.me)) return rtRaw(rec[s.sender]);
        return rtRaw(rec[s.group]) || '—';
      }
      function soOpenThread(chat, key) {
        rtAll$(chat, '.chat-item').forEach(function (b) {
          var on = rtSame(b.getAttribute('data-thread'), key);
          b.classList.toggle('is-on', on);
          if (on) { b.classList.remove('is-unread'); b.setAttribute('aria-current', 'true'); } else b.removeAttribute('aria-current');
        });
        rtAll$(chat, '.chat-thread').forEach(function (t) { t.hidden = !rtSame(t.getAttribute('data-thread'), key); });
        chat.classList.add('is-open');
        soScroll(chat);
      }
      function soScroll(chat) {
        var t = rtAll$(chat, '.chat-thread').filter(function (x) { return !x.hidden; })[0], box = t && t.querySelector('.chat-msgs');
        if (box) box.scrollTop = box.scrollHeight;
      }
      function soBubble(chat, rec) {
        var s = soSpec(chat, 'data-chat'), who = s.sender ? rtRaw(rec[s.sender]) : '', mine = !s.me || rtSame(who, s.me) || rtSame(who, rtWho());
        var at = s.sent ? rtRaw(rec[s.sent]) : '';
        var html = '<div class="chat-msg ' + (mine ? 'is-me' : 'is-them') + '" data-id="' + rtEsc(rec.id) + '">';
        if (!mine) html += '<span class="avatar chat-avatar-sm gal-tone-' + soTone(who) + '" title="' + rtEsc(who) + '" aria-hidden="true">' + rtEsc(rtInitials(who || '?')) + '</span>';
        html += '<div class="chat-msg-main"><div class="chat-bubble">' + rtEsc(s.text ? rtRaw(rec[s.text]) : '') + '</div>'
          + (at ? '<time class="chat-at" datetime="' + rtEsc(at) + '">' + rtEsc(rtDisplay(rtField(chat.getAttribute('data-poc-entity'), s.sent), at)) + '</time>' : '') + '</div>';
        var tpl = chat.querySelector('template[data-poc-row-actions]');
        if (tpl) html += '<div class="chat-msg-actions">' + tpl.innerHTML + '</div>';
        return html + '</div>';
      }
      function soChatAdd(chat, rec) {
        var s = soSpec(chat, 'data-chat'), key = soThreadKey(chat, rec);
        var thread = rtAll$(chat, '.chat-thread').filter(function (t) { return rtSame(t.getAttribute('data-thread'), key); })[0];
        var item = rtAll$(chat, '.chat-item').filter(function (b) { return rtSame(b.getAttribute('data-thread'), key); })[0];
        if (!thread) {
          var pane = chat.querySelector('.chat-pane'), composer = pane.querySelector('.chat-composer');
          thread = document.createElement('div');
          thread.className = 'chat-thread';
          thread.setAttribute('data-thread', key);
          thread.innerHTML = '<header class="chat-head"><button type="button" class="chat-back" data-chat-back aria-label="Back to chats" data-no-toast><i class="bi bi-arrow-left"></i></button><span class="avatar chat-avatar gal-tone-' + soTone(key) + '" aria-hidden="true">' + rtEsc(rtInitials(key)) + '</span><div class="chat-head-main"><div class="chat-name">'
            + rtEsc(key) + '</div><div class="chat-head-sub">Active now</div></div></header><div class="chat-msgs" role="log" aria-live="polite"></div>';
          pane.insertBefore(thread, composer);
        }
        if (!item) {
          var list = chat.querySelector('.chat-list'), li = document.createElement('li');
          li.innerHTML = '<button type="button" class="chat-item" data-thread="' + rtEsc(key) + '" data-no-toast><span class="avatar chat-avatar gal-tone-' + soTone(key) + '" aria-hidden="true">'
            + rtEsc(rtInitials(key)) + '</span><span class="chat-item-main"><span class="chat-name">' + rtEsc(key) + '</span><span class="chat-last"></span></span><span class="chat-time"></span><span class="chat-dot" aria-hidden="true"></span></button>';
          list.insertBefore(li, list.firstChild);
          item = li.querySelector('.chat-item');
        }
        thread.querySelector('.chat-msgs').insertAdjacentHTML('beforeend', soBubble(chat, rec));
        var who = s.sender ? rtRaw(rec[s.sender]) : '', mine = !s.me || rtSame(who, s.me) || rtSame(who, rtWho());
        item.querySelector('.chat-last').textContent = (mine ? 'You: ' : '') + (s.text ? rtRaw(rec[s.text]) : '');
        item.querySelector('.chat-time').textContent = 'now';
        var listEl = chat.querySelector('.chat-list'), row = item.closest('li');
        if (row && listEl.firstChild !== row) listEl.insertBefore(row, listEl.firstChild);
        if (!mine && !item.classList.contains('is-on')) item.classList.add('is-unread');
        if (!thread.hidden) soScroll(chat);
      }
      document.addEventListener('click', function (ev) {
        if (!rtOn || !ev.target.closest) return;
        var chat = soChatOf(ev.target);
        if (!chat) return;
        var item = ev.target.closest('.chat-item');
        if (item) { soOpenThread(chat, item.getAttribute('data-thread')); return; }
        if (ev.target.closest('[data-chat-back]')) { chat.classList.remove('is-open'); return; }
        if (ev.target.closest('[data-chat-photo]')) toast('Pick a photo to send');
      });
      document.addEventListener('input', function (ev) {
        var box = rtOn && ev.target.closest && ev.target.closest('.chat [data-chat-search]');
        if (!box) return;
        var q = box.value.trim().toLowerCase();
        rtAll$(soChatOf(box), '.chat-list > li').forEach(function (li) { li.hidden = q && li.textContent.toLowerCase().indexOf(q) < 0; });
      });
      document.addEventListener('submit', function (ev) {
        var form = rtOn && ev.target.closest && ev.target.closest('.chat [data-chat-form]');
        if (!form) return;
        ev.preventDefault();
        var chat = soChatOf(form), s = soSpec(chat, 'data-chat'), input = form.querySelector('input[name="message"]');
        var text = (input.value || '').trim();
        if (!text) return;
        var open = chat.querySelector('.chat-item.is-on'), key = open ? open.getAttribute('data-thread') : '';
        var values = {};
        if (s.text) values[s.text] = text;
        if (s.sender) values[s.sender] = s.me || soMe();
        if (s.group && key && key !== 'all' && key !== '—') values[s.group] = key;
        pocStore.add(chat.getAttribute('data-poc-entity'), values);
        input.value = '';
        input.focus();
      });

      // ================================================================ profile
      function soProfOf(el) { return el.closest && el.closest('.prof[data-profile]'); }
      function soShowPerson(prof, id) {
        rtAll$(prof, '.prof-person').forEach(function (b) {
          var on = b.getAttribute('data-id') === String(id);
          b.classList.toggle('is-on', on);
          if (on) b.setAttribute('aria-current', 'true'); else b.removeAttribute('aria-current');
        });
        rtAll$(prof, '.prof-page').forEach(function (p) { p.hidden = p.getAttribute('data-id') !== String(id); });
      }
      function soNewProfile(prof, rec) {
        var e = prof.getAttribute('data-poc-entity'), s = soSpec(prof, 'data-profile'), name = s.person ? rtRaw(rec[s.person]) : rtKeyText(e, rec);
        var sub = (s.subs || []).map(function (k) { return pocStore.text(e, rec, k); }).filter(Boolean);
        var li = document.createElement('li');
        li.innerHTML = '<button type="button" class="prof-person" data-id="' + rtEsc(rec.id) + '" data-no-toast><span class="avatar gal-tone-' + soTone(name) + '" aria-hidden="true">'
          + rtEsc(rtInitials(name)) + '</span><span class="prof-person-main"><span class="prof-person-name">' + rtEsc(name) + '</span><span class="prof-person-sub">' + rtEsc(sub[0] || '') + '</span></span></button>';
        prof.querySelector('.prof-list').appendChild(li);
        var page = document.createElement('article');
        page.className = 'prof-page';
        page.setAttribute('data-id', rec.id);
        page.hidden = true;
        var tpl = prof.querySelector('template[data-poc-row-actions]');
        page.innerHTML = '<div class="prof-cover gal-tone-' + soTone(name) + '"><i class="bi bi-image" aria-hidden="true"></i></div><div class="prof-head"><span class="avatar prof-avatar gal-tone-' + soTone(name)
          + '" aria-hidden="true">' + rtEsc(rtInitials(name)) + '</span><div class="prof-id"><h3 class="prof-name" data-poc-title>' + rtEsc(name) + '</h3><div class="prof-sub">' + rtEsc(sub.join(' · ')) + '</div></div>'
          + (tpl ? '<div class="prof-actions">' + tpl.innerHTML + '</div>' : '') + '</div><div class="prof-panel"><dl class="kv">' + rtFields(e).map(function (f) {
            return '<dt>' + rtEsc(f.name) + '</dt><dd data-field="' + rtEsc(f.key) + '">' + rtCell(e, f.key, rec, true) + '</dd>';
          }).join('') + '</dl></div>';
        prof.querySelector('.prof-pages').appendChild(page);
        return page;
      }
      document.addEventListener('click', function (ev) {
        if (!rtOn || !ev.target.closest) return;
        var prof = soProfOf(ev.target);
        if (!prof) return;
        var person = ev.target.closest('.prof-person');
        if (person) { soShowPerson(prof, person.getAttribute('data-id')); return; }
        var tab = ev.target.closest('[data-prof-tab]');
        if (tab) {
          var page = tab.closest('.prof-page'), key = tab.getAttribute('data-prof-tab');
          rtAll$(page, '.prof-tab').forEach(function (b) { var on = b === tab; b.classList.toggle('is-on', on); b.setAttribute('aria-selected', on ? 'true' : 'false'); });
          rtAll$(page, '.prof-panel').forEach(function (p) { p.hidden = p.getAttribute('data-prof-panel') !== key; });
        }
      });
      document.addEventListener('input', function (ev) {
        var box = rtOn && ev.target.closest && ev.target.closest('.prof [data-prof-search]');
        if (!box) return;
        var q = box.value.trim().toLowerCase();
        rtAll$(soProfOf(box), '.prof-list > li').forEach(function (li) { li.hidden = q && li.textContent.toLowerCase().indexOf(q) < 0; });
      });

      // ================================================================ notifications (the bell)
      function soNotifOf(el) { return el.closest && el.closest('.notif[data-notifications]'); }
      function soNotifRefresh(box) {
        var filter = (box.querySelector('.notif-tab.is-on') || {}).getAttribute ? box.querySelector('.notif-tab.is-on').getAttribute('data-notif-filter') : 'all';
        var items = rtAll$(box, '.notif-item'), unread = 0;
        items.forEach(function (li) {
          var isUnread = li.classList.contains('is-unread');
          if (isUnread) unread++;
          li.hidden = filter === 'unread' && !isUnread;
          var dot = li.querySelector('.notif-dot');
          if (dot) dot.setAttribute('aria-label', isUnread ? 'Unread' : 'Read');
        });
        var count = box.querySelector('.notif-count');
        if (count) count.textContent = unread;
      }
      function soNotifRead(box, li) {
        if (!li.classList.contains('is-unread')) return;
        var s = soSpec(box, 'data-notifications'), e = box.getAttribute('data-poc-entity');
        li.classList.remove('is-unread');
        if (s.read) { var patch = {}; patch[s.read] = true; pocStore.update(e, li.getAttribute('data-id'), patch); }
        soNotifRefresh(box);
      }
      document.addEventListener('click', function (ev) {
        if (!rtOn || !ev.target.closest) return;
        var box = soNotifOf(ev.target);
        if (!box) return;
        var tab = ev.target.closest('[data-notif-filter]');
        if (tab) {
          rtAll$(box, '.notif-tab').forEach(function (b) { var on = b === tab; b.classList.toggle('is-on', on); b.setAttribute('aria-selected', on ? 'true' : 'false'); });
          soNotifRefresh(box);
          return;
        }
        if (ev.target.closest('[data-notif-all-read]')) {
          rtAll$(box, '.notif-item.is-unread').forEach(function (li) { soNotifRead(box, li); });
          return;
        }
        var li = ev.target.closest('.notif-item');
        if (li && !ev.target.closest('.notif-actions')) soNotifRead(box, li);
      });

      // ================================================================ store → the three blocks
      document.addEventListener('poc:storechange', function (ev) {
        var d = ev.detail || {}, e = d.entity, rec = d.record;
        if (!e) return;
        rtAll$(document, '.feed[data-feed]').forEach(function (feed) {
          var s = soSpec(feed, 'data-feed');
          if (s.comments && s.comments.entity === e && d.action === 'add' && rec) { soAddComment(feed, rec); return; }
          if (feed.getAttribute('data-poc-entity') !== e || !d.id) return;
          var card = rtById(feed, '.feed-card', d.id);
          if (d.action === 'remove') { if (card) card.remove(); return; }
          if (!rec) return;
          if (d.action === 'add' && !card) {
            var list = feed.querySelector('.feed-list');
            var empty = list.querySelector('.empty-state');
            if (empty) empty.remove();
            card = soNewCard(feed, rec);
            list.insertBefore(card, list.firstChild);
          } else if (card) soRefreshCard(feed, card, rec);
          soFeedFilter(feed);
        });
        rtAll$(document, '.chat[data-chat]').forEach(function (chat) {
          if (chat.getAttribute('data-poc-entity') !== e || !rec) return;
          if (d.action === 'add') soChatAdd(chat, rec);
          else if (d.action === 'remove') { var m = rtById(chat, '.chat-msg', d.id); if (m) m.remove(); }
        });
        rtAll$(document, '.prof[data-profile]').forEach(function (prof) {
          if (prof.getAttribute('data-poc-entity') !== e || !d.id) return;
          var page = rtById(prof, '.prof-page', d.id), person = rtById(prof, '.prof-person', d.id);
          if (d.action === 'remove') { if (page) page.remove(); if (person) person.closest('li').remove(); return; }
          if (!rec) return;
          if (!page && d.action === 'add') { soNewProfile(prof, rec); soShowPerson(prof, rec.id); return; }
          if (page) {
            rtFillDetail(page, e, rec);
            var s = soSpec(prof, 'data-profile'), name = s.person ? rtRaw(rec[s.person]) : '';
            if (name) {
              rtAll$(page, '.prof-name').forEach(function (h) { h.textContent = name; });
              if (person) person.querySelector('.prof-person-name').textContent = name;
            }
            rtApplyWhen(page, (rtMeta(e) || {}).status ? rtRaw(rec[rtMeta(e).status]) : '');
          }
        });
      });

      if (rtOn) {
        soTimes(document);
        rtAll$(document, '.chat[data-chat]').forEach(soScroll);
      }
