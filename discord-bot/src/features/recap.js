import { AttachmentBuilder, EmbedBuilder } from 'discord.js';
import { getGuild } from '../guildStore.js';
import { log } from '../logger.js';

/**
 * Post a stream recap (sent by Game Hunter → /recap) as an embed in the server's
 * recap channel (falling back to the tavern, then the clips channel). When it comes with a
 * picture, that is shown and the text becomes its description for screen readers.
 */
export async function postRecap(client, guildId, recapText, { image, accent } = {}) {
  const cfg = getGuild(guildId);
  const channelId = cfg.recapChannelId || cfg.tavernChannelId || cfg.clipChannelId;
  if (!channelId) return false;

  const ch = await client.channels.fetch(channelId).catch(() => null);
  if (!ch || !ch.isTextBased()) return false;

  const text = String(recapText || '').trim().slice(0, 4000);
  if (!text) return false;

  const color = /^#[0-9a-f]{6}$/i.test(accent || '') ? parseInt(accent.slice(1), 16) : 0x7cc44a;
  const embed = () => new EmbedBuilder().setColor(color).setTitle('🦎 Stream Recap').setTimestamp();

  const png = pngFrom(image);
  if (png) {
    const file = new AttachmentBuilder(png, { name: 'stream-recap.png', description: text.slice(0, 1000) });
    const sent = await ch.send({ embeds: [embed().setImage('attachment://stream-recap.png')], files: [file] })
      .catch((e) => { log.error('postRecap picture failed, sending text:', e?.message); return null; });
    if (sent) return true;   // otherwise (say, no Attach Files permission) the text still goes
  }

  const sent = await ch.send({ embeds: [embed().setDescription(text)] }).catch((e) => { log.error('postRecap send failed:', e?.message); return null; });
  return !!sent;
}

/** The picture's bytes, or null if there is none or it isn't a PNG. */
function pngFrom(base64) {
  if (typeof base64 !== 'string' || !base64) return null;
  const buf = Buffer.from(base64, 'base64');
  return buf.subarray(0, 8).equals(Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])) ? buf : null;
}
