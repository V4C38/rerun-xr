"""Offline Chatterbox Turbo synthesis matching the pinned official ONNX example.

One loaded engine reuses the selected, hash-verified Alba conditioning. This is
also the authored-clip generator; it performs no downloads or audio pitch edits.
"""
from dataclasses import dataclass
import hashlib
import math
from pathlib import Path
import time


@dataclass
class GeneratedSpeech:
    samples: object
    sample_rate: int
    token_count: int
    inference_seconds: float
    first_token_seconds: float
    token_ids: object


class ChatterboxTts:
    def __init__(self, root, profile, threads=2):
        import numpy as np
        import onnxruntime as ort
        from tokenizers import Tokenizer
        if ort.__version__ != '1.24.4':
            raise ValueError('Chatterbox requires the pinned ONNX Runtime1.24.4')
        if threads not in (1, 2, 4):
            raise ValueError('Unsupported synthesis thread count')
        if profile.get('sampling') != 'greedy' or profile.get('repetition_penalty') != 1.2 or profile.get('max_new_tokens') != 512:
            raise ValueError('Selected Chatterbox decoding profile differs')
        self.np = np
        self.root = Path(root).resolve()
        self.profile = profile
        self.threads = threads
        options = ort.SessionOptions()
        options.intra_op_num_threads = threads
        options.inter_op_num_threads = 1
        options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
        self.sessions = {name: ort.InferenceSession(str(self.path(profile[name])), sess_options=options,
            providers=['CPUExecutionProvider']) for name in ('embed_tokens', 'language_model', 'conditional_decoder')}
        self.tokenizer = Tokenizer.from_file(str(self.path(profile['tokenizer'])))
        self.conditioning = {}
        for name in ('cond_emb', 'prompt_token', 'speaker_embeddings', 'speaker_features'):
            row = profile['conditioning'][name]
            dtype = '<i8' if row['dtype'] == 'int64' else '<f4' if row['dtype'] == 'float32' else None
            shape = row['shape']
            if dtype is None or not shape or len(shape) > 4 or any(type(x) is not int or x <= 0 for x in shape) or math.prod(shape) > 8_000_000:
                raise ValueError('Invalid selected voice tensor shape/type')
            data = self.path(row['path']).read_bytes()
            if len(data) != math.prod(shape) * np.dtype(dtype).itemsize or hashlib.sha256(data).hexdigest() != row['sha256']:
                raise ValueError('Selected voice conditioning identity differs')
            value = np.frombuffer(data, dtype=dtype).reshape(shape)
            if not np.isfinite(value).all():
                raise ValueError('Nonfinite selected voice conditioning')
            self.conditioning[name] = value

    def path(self, relative):
        result = (self.root / relative).resolve()
        if not result.is_relative_to(self.root) or not result.is_file():
            raise ValueError('Missing or escaped Chatterbox asset')
        return result

    def generate(self, text):
        np = self.np
        if not isinstance(text, str) or not text.strip() or len(text) > 512:
            raise ValueError('Speech text exceeds local bounds')
        began = time.monotonic()
        lm = self.sessions['language_model']
        # The tokenizer's official TemplateProcessing appends TWO endoftext IDs.
        input_ids = np.asarray([self.tokenizer.encode(text).ids], dtype=np.int64)
        generated = np.asarray([[6561]], dtype=np.int64)
        first_token = None
        ended = False
        for index in range(self.profile['max_new_tokens']):
            embeds = self.sessions['embed_tokens'].run(None, {'input_ids': input_ids})[0]
            if index == 0:
                embeds = np.concatenate([self.conditioning['cond_emb'], embeds], axis=1)
                batch, length, _ = embeds.shape
                cache = {row.name: np.zeros([batch, 16, 0, 64], dtype=np.float16 if row.type == 'tensor(float16)' else np.float32)
                         for row in lm.get_inputs() if 'past_key_values' in row.name}
                mask = np.ones([batch, length], dtype=np.int64)
                positions = np.arange(length, dtype=np.int64).reshape(1, -1).repeat(batch, axis=0)
            logits, *present = lm.run(None, dict(inputs_embeds=embeds, attention_mask=mask, position_ids=positions, **cache))
            scores = logits[:, -1, :].copy()
            selected = np.take_along_axis(scores, generated, axis=1)
            np.put_along_axis(scores, generated, np.where(selected < 0, selected * 1.2, selected / 1.2), axis=1)
            input_ids = np.argmax(scores, axis=-1, keepdims=True).astype(np.int64)
            generated = np.concatenate([generated, input_ids], axis=-1)
            if first_token is None:
                first_token = time.monotonic() - began
            if (input_ids.flatten() == 6562).all():
                ended = True
                break
            mask = np.concatenate([mask, np.ones([batch, 1], dtype=np.int64)], axis=1)
            positions = positions[:, -1:] + 1
            cache = dict(zip(cache, present))
        if not ended:
            raise RuntimeError('Local speech did not reach EOS within its bounded generation')
        speech_tokens = np.concatenate([self.conditioning['prompt_token'], generated[:, 1:-1],
            np.full([batch, 3], 4299, dtype=np.int64)], axis=1)
        samples = np.asarray(self.sessions['conditional_decoder'].run(None, dict(speech_tokens=speech_tokens,
            speaker_embeddings=self.conditioning['speaker_embeddings'], speaker_features=self.conditioning['speaker_features']))[0]).reshape(-1)
        rate = self.profile['sample_rate']
        if rate != 24000 or samples.size == 0 or samples.size > rate * 45 or not np.isfinite(samples).all():
            raise RuntimeError('Generated speech is invalid or exceeds bounds')
        rms = float(np.sqrt(np.mean(samples * samples)))
        if not .00001 < rms < .8 or float(np.mean(np.abs(samples) >= .99)) > .02:
            raise RuntimeError('Local speech audio quality check failed')
        return GeneratedSpeech(samples, rate, int(generated.shape[1] - 2), time.monotonic() - began, first_token, generated[0].tolist())
