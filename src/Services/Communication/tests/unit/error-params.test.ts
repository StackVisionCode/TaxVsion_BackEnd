import { describe, expect, it } from 'vitest';
import { errorBody, makeError } from '../../src/domain/shared/result.js';
import { failAck } from '../../src/contracts/socket/socket-envelope.js';
import { makeMessageBody } from '../../src/domain/conversations/message-body.js';

// i18n (DP-36): `params` opcional, mismo contrato que el `Error` de .NET; sin params el cuerpo no cambia.
describe('error params', () => {
  it('an error without params keeps the exact shape', () => {
    const error = makeError('Chat.Message.EmptyBody', 'Message body cannot be empty.');

    expect(error).toStrictEqual({ code: 'Chat.Message.EmptyBody', message: 'Message body cannot be empty.' });
    expect(errorBody(error)).toStrictEqual({ code: 'Chat.Message.EmptyBody', message: 'Message body cannot be empty.' });
    expect(failAck(error)).toStrictEqual({ ok: false, code: 'Chat.Message.EmptyBody', message: 'Message body cannot be empty.' });
  });

  it('an error with params sends them in the HTTP body and in the socket ack', () => {
    const error = makeError('Chat.Reaction.LimitReached', 'You can add up to 5 reactions to a message.', { max: 5 });

    expect(errorBody(error)).toStrictEqual({
      code: 'Chat.Reaction.LimitReached',
      message: 'You can add up to 5 reactions to a message.',
      params: { max: 5 },
    });
    expect(failAck(error)).toStrictEqual({
      ok: false,
      code: 'Chat.Reaction.LimitReached',
      message: 'You can add up to 5 reactions to a message.',
      params: { max: 5 },
    });
  });

  it('a message body too long sends the limit', () => {
    const result = makeMessageBody('x'.repeat(4001));

    expect(result.isSuccess).toBe(false);
    if (result.isSuccess) return;
    expect(result.error.message).toBe('Message body exceeds 4000 chars.');
    expect(result.error.params).toStrictEqual({ maxLength: 4000 });
  });
});
