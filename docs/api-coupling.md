# What pins cnet to Telegram.Bot

Written while planning the "own client" (Phase 5) work, so the size of that job is a number rather
than a feeling. Measured by reflecting over the built assemblies, every *public* member whose
signature touches a `Telegram.Bot` type.

| Package | Public members | Distinct Telegram.Bot types |
|---|---:|---:|
| `Cnet` | 73 | 15 |
| `Cnet.Redis` | 3 | 2 |
| `Cnet.Testing` | 4 | 4 |
| `Cnet.AspNetCore` | 0 | 0 |
| **Total** | **80** | **18** |

The 18 types:

```
Telegram.Bot.ITelegramBotClient                    Telegram.Bot.Types.Message
Telegram.Bot.Exceptions.IExceptionParser           Telegram.Bot.Types.Update
Telegram.Bot.Requests.SendMessageRequest           Telegram.Bot.Types.User
Telegram.Bot.Types.CallbackQuery                   Telegram.Bot.Types.ChatFullInfo
Telegram.Bot.Types.ChatMember                      Telegram.Bot.Types.TGFile
Telegram.Bot.Types.IAlbumInputMedia                Telegram.Bot.Types.InputRichMessage
Telegram.Bot.Types.Enums.ChatAction                Telegram.Bot.Types.Enums.ParseMode
Telegram.Bot.Types.Enums.UpdateType                Telegram.Bot.Types.ReplyMarkups.ReplyMarkup
Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup
Telegram.Bot.Types.ReplyMarkups.ReplyKeyboardMarkup
```

## Why this is a rewrite and not a refactor

The count looks small, but the coupling is *central*, not peripheral:

- `CnetClient` is the send API. Its 40+ methods take and return `Message`, `User`, `ReplyMarkup`,
  `ParseMode`, `ChatAction`, `TGFile`, `InputRichMessage` — roughly a third of the public surface.
- `UpdateContext` and every context derived from it (`MessageContext`, `CommandContext`,
  `CallbackContext`, `AlbumContext`) carry `Update`, `Message`, `User`, `CallbackQuery`. That is
  the type every handler signature is written against.
- `GetAlternateLookup`-based routing, sessions, albums, the Redis queue and the test harness all
  serialize or store those same models (`Update` in the queue, `Message` in album buffers).

So "remove the dependency" means owning the model layer, the JSON contracts and the transport at
once. A compatibility package cannot paper over it with wrappers without either

1. copying every update between two model sets (a per-update cost, in the hot path), or
2. making cnet's types alias Telegram.Bot's (which is exactly the dependency we are removing).

Either way the handler-facing API changes, which is why this is a 2.0 change, as the plan says.

## Suggested sequencing so the tree never breaks

1. **Freeze the surface you must keep.** The 80 members above are the contract; a compatibility
   package has to re-export or map all of them.
2. **Define `Cnet.BotApi` models first, in isolation** — new project, own tests, nothing else
   references it. The current tree has this project half-written and it does not compile, which
   blocks every other package and the whole test suite.
3. **Add the adapter (`Cnet.TelegramBot`) once the models are green**, and switch one call site at
   a time behind an internal seam.
4. **Delete the old references last**, when nothing but the adapter names them.

Step 2 is the one that has to land on its own branch: while `Cnet.BotApi` is red, nobody can run
the suite, so no one can tell a regression from a work-in-progress.
