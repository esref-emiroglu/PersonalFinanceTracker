# Manuel Test Kontrol Listesi

Bu liste uygulamayı Visual Studio'dan başlattıktan sonra temel iş akışlarını elle kontrol etmek içindir. Gerçek kişisel bilgiler yerine örnek kayıtlar kullanın; isterseniz test bitince eklediğiniz örnek kayıtları uygulama içinden silin.

## Kayıt ekleme

- [ ] Bir gelir kaydı ekleyin; açıklama, pozitif tutar, kategori ve tarih girin. Kayıt listede ve gelir toplamında görünmeli.
- [ ] Bir gider kaydı ekleyin. Kayıt listede ve gider toplamında görünmeli; bakiye doğru güncellenmeli.
- [ ] Açıklama veya kategori boşken kaydetmeyi deneyin. Türkçe uyarı çıkmalı ve kayıt eklenmemeli.
- [ ] Sıfır veya negatif tutar girin. Türkçe uyarı çıkmalı ve kayıt eklenmemeli.

## Düzenleme ve silme

- [ ] Bir satır seçip düzenleyin. Değişiklik aynı kayıtta görünmeli; yeni satır oluşmamalı.
- [ ] Düzenlenen kayıt sonrası liste, toplamlar ve ilgili aylık rapor güncellenmeli.
- [ ] Bir satırı silin ve onay/sonuç mesajını kontrol edin. Satır kaybolmalı ve toplamlar güncellenmeli.
- [ ] Uygulamayı kapatıp yeniden açın. Silinmeyen kayıtlar SQLite'tan geri yüklenmeli.

## Filtreler

- [ ] Bir kategori seçin; işlem listesinde yalnızca o kategorinin kayıtları kalmalı.
- [ ] Başlangıç ve bitiş tarihlerini seçin. Sınır günlerindeki kayıtlar dahil olmalı.
- [ ] Bir tarih aralığında kayıt yoksa bilgi mesajını kontrol edin.
- [ ] “Bu Ay” ve “Filtreleri Temizle” seçeneklerini kontrol edin.
- [ ] Filtreler listeyi süzerken genel toplam kartlarının tüm kayıtları kapsadığını doğrulayın.

## Aylık rapor ve grafik

- [ ] Deneme kaydının tarihini seçilen aya ayarlayın; ay/yıl seçicilerinden o dönemi seçin.
- [ ] Aylık gelir, gider ve net bakiye değerlerini kayıtlarla karşılaştırın.
- [ ] Son altı ay grafiğindeki gelir/gider değerlerini örnek kayıtlarla karşılaştırın.
- [ ] İşlem olmayan bir ay seçin; aylık değerlerin sıfır olduğunu ve grafikte boş ayların yer aldığını kontrol edin.

## Bütçeler ve hedefler

- [ ] Bir kategori ve ay seçip bütçe oluşturun. Harcama, kalan tutar ve ilerleme çubuğu görünmeli.
- [ ] Bütçeyi aşan örnek gider ekleyin. Aşım rengi ve uyarı tutarı güncellenmeli.
- [ ] Bütçeyi düzenleyip uygulamayı yeniden açın. Değişikliğin kaldığını kontrol edin.
- [ ] Birikim hedefi oluşturun, düzenleyin ve silin. Her silme işleminde onay sorulmalı.
- [ ] Hedef tutarını aşan birikim değeri girin. İlerleme %100 üzerinde gösterilmeli ve hedefe ulaşıldı mesajı görünmeli.
- [ ] Uygulamayı yeniden açıp bütçe ve hedeflerin korunduğunu kontrol edin.

## Grafik etkileşimi ve pencere boyutu

- [ ] Aylık grafikte bir gelir veya gider çubuğunun üzerine gelin. Ayın gelir, gider ve net tutarları TL olarak görünmeli.
- [ ] Kategori grafiğinde bir kategori satırının üzerine gelin. Tutar ve toplam gider içindeki yüzdesi görünmeli.
- [ ] Çok sayıda kategori ekleyin. Grafikte sığmayanlar “Diğer” satırında birleştirilmeli.
- [ ] Uygulamayı normal, büyütülmüş ve pencere boyutlandırılabilir en dar boyutta kontrol edin.
- [ ] Fareyle grafik dışına çıkın. Bilgi balonu kapanmalı.
